using System.Globalization;
using System.Text;
using System.Text.Json;
using Application.Abstractions.Authentication;
using Application.Abstractions.Pagination;
using Application.DTOs.Admin;
using Application.DTOs.Employees;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Persistence;

namespace Infrastructure.Services;

/// <summary>
/// Reading the audit log (03-design §7.5, §7.7). Scope is decided here, in the query: everything with
/// <c>audit.read</c>, own rows with <c>audit.view_own</c>, rows done by supervised employees for their audit
/// supervisors (IP, user agent and Identity old / new values blanked, S4).
/// </summary>
internal sealed class AuditQueryService(
    ApplicationDbContext db,
    ICurrentUser currentUser,
    IAuditService audit) : IAuditQueryService
{
    public const int MaxRangeDays = 92;
    public const int MaxExportRows = 50_000;

    public Task<Result<PagedResult<AuditLogItem>>> SearchAsync(AuditQueryParameters query, CancellationToken ct = default) =>
        PageAsync(db.AuditLogs, query, blank: false, ct);

    public Task<Result<PagedResult<AuditLogItem>>> SearchOwnAsync(AuditQueryParameters query, CancellationToken ct = default) =>
        PageAsync(db.AuditLogs.Where(a => a.UserId == currentUser.UserId), query with { UserId = null }, blank: false, ct);

    public Task<Result<PagedResult<AuditLogItem>>> SearchSupervisedAsync(AuditQueryParameters query, CancellationToken ct = default)
    {
        var me = currentUser.UserId;
        var employees = db.AuditSupervisions.Where(s => s.SupervisorUserId == me).Select(s => s.EmployeeUserId);
        var rows = db.AuditLogs.Where(a => a.UserId != null && employees.Contains(a.UserId.Value));
        if (query.EmployeeId is { } employee)
            rows = rows.Where(a => a.UserId == employee);
        return PageAsync(rows, query with { UserId = null }, blank: !currentUser.HasPermission(Permissions.Audit.Read), ct);
    }

    public async Task<IReadOnlyList<UserReference>> SupervisedEmployeesAsync(CancellationToken ct = default)
    {
        var me = currentUser.UserId;
        return await (
                from s in db.AuditSupervisions
                join u in db.Users on s.EmployeeUserId equals u.Id
                where s.SupervisorUserId == me
                orderby u.FirstNameEn, u.LastNameEn
                select new UserReference(u.Id, u.FirstNameEn + " " + u.LastNameEn, u.FirstNameAr + " " + u.LastNameAr, Genders.ToApi(u.Gender), db.UserPhotos.Where(p => p.UserId == u.Id).Select(p => p.Version).FirstOrDefault()))
            .AsNoTracking().ToListAsync(ct);
    }

    public async Task<Result<AuditLogDetail>> GetAsync(Guid id, CancellationToken ct = default)
    {
        var row = await db.AuditLogs.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
        if (row is null)
            return AuditErrors.NotFound;

        bool blank;
        if (currentUser.HasPermission(Permissions.Audit.Read))
            blank = false;
        else if (row.UserId == currentUser.UserId && currentUser.HasPermission(Permissions.Audit.ViewOwn))
            blank = false;
        else if (row.UserId is { } actor
                 && await db.AuditSupervisions.AnyAsync(s => s.SupervisorUserId == currentUser.UserId && s.EmployeeUserId == actor, ct))
            blank = true;
        else
            return AuditErrors.NotFound;   // no hint that the row exists

        var names = await NamesAsync([row], ct);
        var item = ToItem(row, names, blank);
        var hideValues = blank && row.Module == AuditModules.Identity;
        return new AuditLogDetail(item.Id, item.Timestamp, item.User, item.Module, item.Action, item.ActionLabelEn, item.ActionLabelAr,
            item.Outcome, item.EntityName, item.EntityId, item.Description, item.IpAddress,
            blank ? null : row.UserAgent, row.RequestPath, row.RequestMethod, row.DurationMs,
            hideValues ? [] : Diff(row.OldValues, row.NewValues), row.FailureReason);
    }

    public async Task<Result> CheckExportAsync(AuditQueryParameters query, CancellationToken ct = default)
    {
        var filtered = Filter(db.AuditLogs, query);
        if (filtered.IsFailure)
            return filtered;
        return await filtered.Value.CountAsync(ct) > MaxExportRows ? AuditErrors.ExportTooLarge : Result.Success();
    }

    public async Task<Result> ExportAsync(AuditQueryParameters query, Stream output, CancellationToken ct = default)
    {
        var filtered = Filter(db.AuditLogs, query);
        if (filtered.IsFailure)
            return filtered;

        var count = 0;
        await using (var writer = new StreamWriter(output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), leaveOpen: true))
        {
            await writer.WriteLineAsync("timestamp_utc,user_email,module,action,outcome,entity,entity_id,description,ip_address");
            await foreach (var a in filtered.Value.OrderByDescending(a => a.TimestampUtc).Take(MaxExportRows).AsNoTracking()
                               .AsAsyncEnumerable().WithCancellation(ct))
            {
                await writer.WriteLineAsync(string.Join(',',
                    Csv(a.TimestampUtc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)), Csv(a.UserEmail), Csv(a.Module),
                    Csv(a.Action.ToString()), Csv(a.Outcome.ToString()), Csv(a.EntityName), Csv(a.EntityId), Csv(a.Description), Csv(a.IpAddress)));
                count++;
            }
        }

        await audit.LogAsync(AuditAction.AuditExported, AuditOutcome.Success, "AuditLog", null,
            $"Audit log exported ({count} rows).",
            newValues: new { query.From, query.To, query.UserId, query.Module, query.Action, query.Outcome, query.EntityName, query.EntityId, query.Search, Rows = count },
            ct: ct);
        return Result.Success();
    }

    // ── helpers ──
    private async Task<Result<PagedResult<AuditLogItem>>> PageAsync(IQueryable<AuditLog> source, AuditQueryParameters query, bool blank, CancellationToken ct)
    {
        var filtered = Filter(source, query);
        if (filtered.IsFailure)
            return filtered.Error;
        var rows = filtered.Value.AsNoTracking();
        var total = await rows.CountAsync(ct);
        var page = await rows.OrderByDescending(a => a.TimestampUtc).ThenByDescending(a => a.Id)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(ct);
        var names = await NamesAsync(page, ct);
        return new PagedResult<AuditLogItem>([.. page.Select(a => ToItem(a, names, blank))], query.Page, query.PageSize, total);
    }

    private static Result<IQueryable<AuditLog>> Filter(IQueryable<AuditLog> rows, AuditQueryParameters q)
    {
        if (q.From is null || q.To is null || q.To <= q.From)
            return Error.BadRequest("Audit.RangeRequired", "A date range (from < to) is required.");
        var from = Utc(q.From.Value);
        var to = Utc(q.To.Value);
        if (to - from > TimeSpan.FromDays(MaxRangeDays))
            return AuditErrors.RangeTooLarge;

        rows = rows.Where(a => a.TimestampUtc >= from && a.TimestampUtc < to);
        if (q.UserId is { } user)
            rows = rows.Where(a => a.UserId == user);
        if (!string.IsNullOrEmpty(q.Module))
        {
            if (!AuditModules.All.Contains(q.Module))
                return AuditErrors.UnknownModule;
            rows = rows.Where(a => a.Module == q.Module);
        }
        if (!string.IsNullOrEmpty(q.Action))
        {
            if (!AuditEventCatalog.TryParse(q.Action, out var d))
                return AuditErrors.UnknownEvent;
            rows = rows.Where(a => a.Action == d.Action);
        }
        if (!string.IsNullOrEmpty(q.Outcome))
        {
            if (!Enum.TryParse<AuditOutcome>(q.Outcome, ignoreCase: true, out var outcome) || !Enum.IsDefined(outcome))
                return Error.BadRequest("Audit.OutcomeInvalid", "Outcome must be Success or Failure.");
            rows = rows.Where(a => a.Outcome == outcome);
        }
        if (!string.IsNullOrEmpty(q.EntityName))
            rows = rows.Where(a => a.EntityName == q.EntityName);
        if (!string.IsNullOrEmpty(q.EntityId))
            rows = rows.Where(a => a.EntityId == q.EntityId);
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            var pattern = $"%{q.Search.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%";
            rows = rows.Where(a => a.Description != null && EF.Functions.ILike(a.Description, pattern));
        }
        return Result.Success(rows);
    }

    private static DateTime Utc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };

    private sealed record ActorInfo(string En, string Ar, Gender? Gender, string? PhotoVersion);

    private async Task<Dictionary<Guid, ActorInfo>> NamesAsync(IEnumerable<AuditLog> rows, CancellationToken ct)
    {
        var ids = rows.Where(r => r.UserId != null).Select(r => r.UserId!.Value).Distinct().ToList();
        var list = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id))
            .Select(u => new
            {
                u.Id,
                En = u.FirstNameEn + " " + u.LastNameEn,
                Ar = u.FirstNameAr + " " + u.LastNameAr,
                u.Gender,
                Photo = db.UserPhotos.Where(p => p.UserId == u.Id).Select(p => p.Version).FirstOrDefault(),
            })
            .ToListAsync(ct);
        return list.ToDictionary(x => x.Id, x => new ActorInfo(x.En, x.Ar, x.Gender, x.Photo));
    }

    private static AuditLogItem ToItem(AuditLog a, Dictionary<Guid, ActorInfo> names, bool blank)
    {
        var d = AuditEventCatalog.Get(a.Action);
        AuditActor? user = a.UserId is { } id
            ? names.TryGetValue(id, out var n)
                ? new AuditActor(id, n.En, n.Ar, a.UserEmail, Genders.ToApi(n.Gender), n.PhotoVersion)
                : new AuditActor(id, a.UserName, null, a.UserEmail)
            : null;
        return new AuditLogItem(a.Id, a.TimestampUtc, user, a.Module, a.Action.ToString(), d.NameEn, d.NameAr, a.Outcome.ToString(),
            a.EntityName, a.EntityId, a.Description, blank ? null : a.IpAddress);
    }

    /// <summary>Field-level diff of the old / new JSON objects; only fields that differ.</summary>
    internal static IReadOnlyList<AuditChange> Diff(string? oldJson, string? newJson)
    {
        var oldFields = Fields(oldJson);
        var newFields = Fields(newJson);
        var changes = new List<AuditChange>();
        foreach (var field in oldFields.Keys.Concat(newFields.Keys).Distinct(StringComparer.Ordinal))
        {
            var hasOld = oldFields.TryGetValue(field, out var o);
            var hasNew = newFields.TryGetValue(field, out var n);
            if (hasOld && hasNew && JsonElement.DeepEquals(o, n))
                continue;
            changes.Add(new AuditChange(field, hasOld ? o : null, hasNew ? n : null));
        }
        return changes;
    }

    private static Dictionary<string, JsonElement> Fields(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                ? doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.Ordinal)
                : new Dictionary<string, JsonElement>(StringComparer.Ordinal) { ["value"] = doc.RootElement.Clone() };
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>CSV field, quoted, with spreadsheet formula injection neutralised.</summary>
    private static string Csv(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return "";
        if (value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
            value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
}
