using System.Globalization;
using System.Text.RegularExpressions;
using Application.DTOs.Admin;
using Application.DTOs.Employees;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Persistence;

namespace Infrastructure.Services;

/// <summary>Configuration lists and read-only system values (feature 03, 03-design §6). No delete.</summary>
internal sealed partial class LookupService(ApplicationDbContext db, IAuditService audit) : ILookupService
{
    private const string Entity = "LookupItem";

    public async Task<LookupBundle> GetBundleAsync(CancellationToken ct = default)
    {
        var items = await db.LookupItems.AsNoTracking().OrderBy(i => i.SortOrder).ThenBy(i => i.NameEn).ToListAsync(ct);

        // Version covers every row (inactive ones too) so a deactivation changes the ETag.
        var stamp = items.Count == 0 ? 0 : items.Max(i => (i.UpdatedAtUtc ?? i.CreatedAtUtc).Ticks);
        var version = string.Create(CultureInfo.InvariantCulture, $"{items.Count:x}-{stamp:x}");

        var lists = LookupLists.All.ToDictionary(l => l.Key,
            l => (IReadOnlyList<LookupItemDto>)[.. items.Where(i => i.ListKey == l.Key && i.IsActive).Select(ToDto)]);
        var system = new Dictionary<string, IReadOnlyList<SystemValueDto>>
        {
            ["priorities"] = Map(SystemValues.Priorities),
            ["complexity"] = Map(SystemValues.Complexity),
            ["confidentiality"] = Map(SystemValues.Confidentiality),
            ["routingPurposes"] = Map(SystemValues.RoutingPurposes),
            ["correspondenceTypes"] = Map(SystemValues.CorrespondenceTypes),
        };
        return new LookupBundle(lists, system, [.. LookupLists.All.Select(l => new LookupListMeta(l.Key, l.NameEn, l.NameAr))], version);

        static IReadOnlyList<SystemValueDto> Map(IReadOnlyList<SystemValue> values) =>
            [.. values.OrderBy(v => v.Order).Select(v => new SystemValueDto(v.Code, v.NameEn, v.NameAr, v.Color, v.Order))];
    }

    public async Task<Result<IReadOnlyList<LookupItemDto>>> ListAsync(string listKey, CancellationToken ct = default)
    {
        if (!LookupLists.Exists(listKey))
            return LookupErrors.UnknownList;
        var items = await db.LookupItems.AsNoTracking().Where(i => i.ListKey == listKey)
            .OrderBy(i => i.SortOrder).ThenBy(i => i.NameEn).ToListAsync(ct);
        return items.Select(ToDto).ToList();
    }

    public async Task<Result<CreatedResponse>> CreateAsync(string listKey, CreateLookupItemRequest request, CancellationToken ct = default)
    {
        if (!LookupLists.Exists(listKey))
            return LookupErrors.UnknownList;
        if (await NameTakenAsync(listKey, request.NameEn, request.NameAr, null, ct))
            return LookupErrors.NameTaken;

        string code;
        if (!string.IsNullOrEmpty(request.Code))
        {
            code = request.Code;
            if (await db.LookupItems.AnyAsync(i => i.ListKey == listKey && i.Code == code, ct))
                return LookupErrors.CodeTaken;
        }
        else
        {
            code = await FreeCodeAsync(listKey, request.NameEn, ct);
        }

        var order = (await db.LookupItems.Where(i => i.ListKey == listKey).MaxAsync(i => (int?)i.SortOrder, ct) ?? 0) + 10;
        var item = LookupItem.Create(listKey, code, request.NameEn, request.NameAr, NormalizeColor(request.Color), order);
        db.LookupItems.Add(item);
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(AuditAction.LookupItemCreated, AuditOutcome.Success, Entity, item.Id.ToString(),
            $"Value {code} added to {listKey}.", newValues: new { ListKey = listKey, item.Code, item.NameEn, item.NameAr, item.Color }, ct: ct);
        return new CreatedResponse(item.Id);
    }

    public async Task<Result> UpdateAsync(string listKey, Guid id, UpdateLookupItemRequest request, CancellationToken ct = default)
    {
        var item = await FindAsync(listKey, id, ct);
        if (item.IsFailure)
            return item;
        if (await NameTakenAsync(listKey, request.NameEn, request.NameAr, id, ct))
            return LookupErrors.NameTaken;

        var v = item.Value;
        var old = new { v.NameEn, v.NameAr, v.Color };
        v.Update(request.NameEn, request.NameAr, NormalizeColor(request.Color));
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(AuditAction.LookupItemUpdated, AuditOutcome.Success, Entity, id.ToString(),
            $"Value {v.Code} of {listKey} updated.", old, new { v.NameEn, v.NameAr, v.Color }, ct: ct);
        return Result.Success();
    }

    public async Task<Result> SetActiveAsync(string listKey, Guid id, bool isActive, CancellationToken ct = default)
    {
        var item = await FindAsync(listKey, id, ct);
        if (item.IsFailure)
            return item;
        var v = item.Value;
        if (v.IsActive == isActive)
            return Result.Success();
        if (isActive) v.Activate(); else v.Deactivate();
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(isActive ? AuditAction.LookupItemActivated : AuditAction.LookupItemDeactivated, AuditOutcome.Success,
            Entity, id.ToString(), $"Value {v.Code} of {listKey} {(isActive ? "activated" : "deactivated")}.",
            new { IsActive = !isActive }, new { IsActive = isActive }, ct: ct);
        return Result.Success();
    }

    public async Task<Result> ReorderAsync(string listKey, IReadOnlyList<Guid> ids, CancellationToken ct = default)
    {
        if (!LookupLists.Exists(listKey))
            return LookupErrors.UnknownList;
        var items = await db.LookupItems.Where(i => i.ListKey == listKey).ToListAsync(ct);
        if (items.Count != ids.Count || !items.Select(i => i.Id).ToHashSet().SetEquals(ids))
            return LookupErrors.OrderMismatch;
        for (var i = 0; i < ids.Count; i++)
            items.First(x => x.Id == ids[i]).SetSortOrder((i + 1) * 10);
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(AuditAction.LookupItemsReordered, AuditOutcome.Success, Entity, null, $"List {listKey} reordered.",
            newValues: new { ListKey = listKey, Order = ids.Select(id => items.First(x => x.Id == id).Code) }, ct: ct);
        return Result.Success();
    }

    private async Task<Result<LookupItem>> FindAsync(string listKey, Guid id, CancellationToken ct)
    {
        if (!LookupLists.Exists(listKey))
            return LookupErrors.UnknownList;
        var item = await db.LookupItems.FirstOrDefaultAsync(i => i.Id == id && i.ListKey == listKey, ct);
        return item is null ? LookupErrors.NotFound : item;
    }

    private Task<bool> NameTakenAsync(string listKey, string nameEn, string nameAr, Guid? exceptId, CancellationToken ct)
    {
        var en = nameEn.Trim().ToLower();
        var ar = nameAr.Trim();
        return db.LookupItems.AnyAsync(i => i.ListKey == listKey && i.Id != exceptId && (i.NameEn.ToLower() == en || i.NameAr == ar), ct);
    }

    private async Task<string> FreeCodeAsync(string listKey, string nameEn, CancellationToken ct)
    {
        var slug = NonCodeChars().Replace(nameEn.Trim().ToLowerInvariant(), "_").Trim('_');
        slug = slug.Length == 0 ? "value" : char.IsAsciiLetterLower(slug[0]) ? slug : "value_" + slug;
        if (slug.Length < 2)
            slug += "_value";
        slug = slug[..Math.Min(slug.Length, 44)].TrimEnd('_');
        var taken = (await db.LookupItems.Where(i => i.ListKey == listKey && i.Code.StartsWith(slug)).Select(i => i.Code).ToListAsync(ct)).ToHashSet();
        if (!taken.Contains(slug))
            return slug;
        for (var i = 2; ; i++)
            if (!taken.Contains($"{slug}_{i}"))
                return $"{slug}_{i}";
    }

    private static string? NormalizeColor(string? color) => string.IsNullOrWhiteSpace(color) ? null : color.Trim().ToUpperInvariant();

    private static LookupItemDto ToDto(LookupItem i) => new(i.Id, i.Code, i.NameEn, i.NameAr, i.Color, i.SortOrder, i.IsSystem, i.IsActive);

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NonCodeChars();
}
