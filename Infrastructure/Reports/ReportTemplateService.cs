using Application.Abstractions.Authentication;
using Application.DTOs.Admin;
using Application.DTOs.Reports;
using Application.DTOs.WorkItems;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Notifications;
using Infrastructure.Persistence;
using Infrastructure.WorkItems;

namespace Infrastructure.Reports;

/// <summary>
/// Report templates (03-design §9, Q8–Q10, 09 §1): names, type, 1–12 sections, 0–3 approval steps (a role or one named user),
/// required attachments as a reminder (V1). Reports copy the template at creation, so a change never touches existing reports.
/// </summary>
internal sealed class ReportTemplateService(
    ApplicationDbContext db, ICurrentUser currentUser, PermissionHolders holders, IAuditService audit, TimeProvider time) : IReportTemplateService
{
    private Guid Me => currentUser.UserId;
    private DateTime Now => time.GetUtcNow().UtcDateTime;

    public async Task<IReadOnlyList<ReportTemplateListItem>> ListAsync(bool includeInactive, CancellationToken ct = default)
    {
        var rows = await db.ReportTemplates.AsNoTracking().Where(t => includeInactive || t.IsActive)
            .OrderByDescending(t => t.IsActive).ThenBy(t => t.NameEn)
            .Select(t => new
            {
                t.Id, t.NameEn, t.NameAr, t.ReportTypeId, t.IsActive, t.TemplateVersion, Sections = t.Sections.Count, Steps = t.Steps.Count,
                Reports = db.Reports.Count(r => r.TemplateId == t.Id), t.UpdatedAtUtc, t.CreatedAtUtc, t.Version,
            }).ToListAsync(ct);
        var types = await TypesAsync(db, rows.Select(r => r.ReportTypeId), ct);
        return [.. rows.Select(t => new ReportTemplateListItem(t.Id, t.NameEn, t.NameAr, types[t.ReportTypeId], t.IsActive, t.TemplateVersion,
            t.Sections, t.Steps, t.Reports, t.UpdatedAtUtc ?? t.CreatedAtUtc, t.Version))];
    }

    public async Task<Result<ReportTemplateDetail>> GetAsync(Guid id, CancellationToken ct = default)
    {
        var t = await db.ReportTemplates.AsNoTracking().Include(x => x.Sections).Include(x => x.Steps).AsSplitQuery()
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return ReportTemplateErrors.NotFound;
        return await ToDetailAsync(t, ct);
    }

    public async Task<Result<ReportTemplateDetail>> CreateAsync(SaveReportTemplateRequest r, CancellationToken ct = default)
    {
        var valid = await ValidateAsync(r, null, ct);
        if (valid.IsFailure) return valid.Error;
        var (sections, steps) = valid.Value;
        var t = ReportTemplate.Create(r.NameEn, r.NameAr, r.Description, r.ReportTypeId, r.RequiredAttachments ?? [], sections, steps, true, Me, Now);
        db.ReportTemplates.Add(t);
        await audit.LogAsync(AuditAction.ReportTemplateCreated, AuditOutcome.Success, ReportTexts.TemplateEntityName, t.Id.ToString(),
            $"Created report template {t.NameEn}.", newValues: new { t.NameEn, t.NameAr, t.ReportTypeId, Sections = sections.Count, Steps = steps.Count }, ct: ct);
        return await ToDetailAsync(t, ct);
    }

    public async Task<Result<ReportTemplateDetail>> UpdateAsync(Guid id, SaveReportTemplateRequest r, CancellationToken ct = default)
    {
        var t = await db.ReportTemplates.Include(x => x.Sections).Include(x => x.Steps).AsSplitQuery().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return ReportTemplateErrors.NotFound;
        if (r.Version is not { } version || version != t.Version) return ReportTemplateErrors.Concurrency;
        db.Entry(t).Property(x => x.Version).OriginalValue = version;
        var valid = await ValidateAsync(r, t, ct);
        if (valid.IsFailure) return valid.Error;
        var (sections, steps) = valid.Value;
        var before = new { t.NameEn, t.NameAr, t.ReportTypeId, t.TemplateVersion, Sections = t.Sections.Count, Steps = t.Steps.Count };
        t.Replace(r.NameEn, r.NameAr, r.Description, r.ReportTypeId, r.RequiredAttachments ?? [], sections, steps, Me, Now);
        try
        {
            await audit.LogAsync(AuditAction.ReportTemplateChanged, AuditOutcome.Success, ReportTexts.TemplateEntityName, t.Id.ToString(),
                $"Changed report template {t.NameEn}.", oldValues: before,
                newValues: new { t.NameEn, t.NameAr, t.ReportTypeId, t.TemplateVersion, Sections = sections.Count, Steps = steps.Count }, ct: ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return ReportTemplateErrors.Concurrency;
        }
        return await ToDetailAsync(t, ct);
    }

    public async Task<Result<ReportTemplateDetail>> SetActiveAsync(Guid id, TemplateActivationRequest r, CancellationToken ct = default)
    {
        var t = await db.ReportTemplates.Include(x => x.Sections).Include(x => x.Steps).AsSplitQuery().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return ReportTemplateErrors.NotFound;
        if (r.Version != t.Version) return ReportTemplateErrors.Concurrency;
        if (t.IsActive == r.Active) return await ToDetailAsync(t, ct);
        if (r.Active && await NameTakenAsync(t.NameEn, t.NameAr, t.Id, ct)) return ReportTemplateErrors.NameTaken;
        db.Entry(t).Property(x => x.Version).OriginalValue = r.Version;
        t.SetActive(r.Active, Me, Now);
        try
        {
            await audit.LogAsync(AuditAction.ReportTemplateActivation, AuditOutcome.Success, ReportTexts.TemplateEntityName, t.Id.ToString(),
                $"{(r.Active ? "Activated" : "Deactivated")} report template {t.NameEn}.", newValues: new { t.NameEn, Active = r.Active }, ct: ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return ReportTemplateErrors.Concurrency;
        }
        return await ToDetailAsync(t, ct);
    }

    /// <summary>Duplicate as a new inactive template named "… (copy)".</summary>
    public async Task<Result<ReportTemplateDetail>> CopyAsync(Guid id, CancellationToken ct = default)
    {
        var source = await db.ReportTemplates.AsNoTracking().Include(x => x.Sections).Include(x => x.Steps).AsSplitQuery()
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (source is null) return ReportTemplateErrors.NotFound;
        static string Copy(string name, string suffix) =>
            (name.Length + suffix.Length > ReportLimits.TemplateNameMax ? name[..(ReportLimits.TemplateNameMax - suffix.Length)] : name) + suffix;
        var t = ReportTemplate.Create(Copy(source.NameEn, " (copy)"), Copy(source.NameAr, " (نسخة)"), source.Description, source.ReportTypeId,
            source.RequiredAttachments, [.. source.Sections.OrderBy(s => s.Position).Select(s => s.ToSpec())],
            [.. source.Steps.OrderBy(s => s.Position).Select(s => s.ToSpec())], false, Me, Now);
        db.ReportTemplates.Add(t);
        await audit.LogAsync(AuditAction.ReportTemplateCreated, AuditOutcome.Success, ReportTexts.TemplateEntityName, t.Id.ToString(),
            $"Copied report template {source.NameEn}.", newValues: new { t.NameEn, CopiedFrom = source.Id }, ct: ct);
        return await ToDetailAsync(t, ct);
    }

    // ── validation ──

    private async Task<Result<(IReadOnlyList<ReportSectionSpec> Sections, IReadOnlyList<ReportStepSpec> Steps)>> ValidateAsync(
        SaveReportTemplateRequest r, ReportTemplate? current, CancellationToken ct)
    {
        static bool Name(string? v) => v is not null && v.Trim().Length is >= ReportLimits.TemplateNameMin and <= ReportLimits.TemplateNameMax;
        if (!Name(r.NameEn) || !Name(r.NameAr)) return ReportTemplateErrors.NameInvalid;
        if (r.Description is { } d && d.Trim().Length > ReportLimits.DescriptionMax) return ReportTemplateErrors.NameInvalid;
        if (!await db.LookupItems.AnyAsync(x => x.Id == r.ReportTypeId && x.ListKey == LookupLists.ReportTypes && x.IsActive, ct)
            && current?.ReportTypeId != r.ReportTypeId)
            return ReportTemplateErrors.TypeInvalid;
        var attachments = (r.RequiredAttachments ?? []).Select(a => a?.Trim() ?? "").ToList();
        if (attachments.Count > ReportLimits.MaxRequiredAttachments || attachments.Any(a => a.Length is 0 or > ReportLimits.RequiredAttachmentNameMax))
            return ReportTemplateErrors.AttachmentsInvalid;

        var sections = r.Sections ?? [];
        if (sections.Count is 0 or > ReportLimits.MaxSections
            || sections.Any(s => !ReportLimits.ValidKey(s.Key) || !ReportSectionKinds.IsValid(s.Kind)
                                 || string.IsNullOrWhiteSpace(s.TitleEn) || s.TitleEn.Trim().Length > ReportLimits.SectionTitleMax
                                 || string.IsNullOrWhiteSpace(s.TitleAr) || s.TitleAr.Trim().Length > ReportLimits.SectionTitleMax
                                 || s.Guidance is { Length: > ReportLimits.GuidanceMax } || s.DefaultText is { Length: > ReportLimits.DefaultTextMax })
            || sections.GroupBy(s => s.Key).Any(g => g.Count() > 1)
            || sections.Count(s => s.Kind == ReportSectionKinds.Recommendations) > 1)
            return ReportTemplateErrors.SectionsInvalid;

        var steps = r.Steps ?? [];
        if (steps.Count > ReportLimits.MaxSteps
            || steps.Any(s => (s.RoleId is null) == (s.UserId is null) || !Name(s.NameEn) || !Name(s.NameAr)))
            return ReportTemplateErrors.StepsInvalid;
        var roleIds = steps.Where(s => s.RoleId is not null).Select(s => s.RoleId!.Value).Distinct().ToList();
        if (roleIds.Count > 0 && await db.Roles.CountAsync(x => roleIds.Contains(x.Id) && x.IsActive, ct) != roleIds.Count)
            return ReportTemplateErrors.StepsInvalid;
        var userIds = steps.Where(s => s.UserId is not null).Select(s => s.UserId!.Value).Distinct().ToList();
        if (userIds.Count > 0 && (await holders.ActiveAmongAsync(Permissions.Reports.Read, userIds, ct)).Count != userIds.Count)
            return ReportTemplateErrors.StepsInvalid;

        if (await NameTakenAsync(r.NameEn, r.NameAr, current?.Id, ct) && (current is null || current.IsActive)) return ReportTemplateErrors.NameTaken;

        IReadOnlyList<ReportSectionSpec> sectionSpecs = [.. sections.Select(s => new ReportSectionSpec(s.Key, s.TitleEn.Trim(), s.TitleAr.Trim(), s.Kind,
            s.IsRequired, string.IsNullOrWhiteSpace(s.Guidance) ? null : s.Guidance.Trim(),
            s.Kind == ReportSectionKinds.Text && !string.IsNullOrWhiteSpace(s.DefaultText) ? s.DefaultText : null))];
        IReadOnlyList<ReportStepSpec> stepSpecs = [.. steps.Select(s => new ReportStepSpec(s.NameEn.Trim(), s.NameAr.Trim(), s.RoleId, s.UserId))];
        return (sectionSpecs, stepSpecs);
    }

    private Task<bool> NameTakenAsync(string nameEn, string nameAr, Guid? except, CancellationToken ct)
    {
        var en = nameEn.Trim().ToLower();
        var ar = nameAr.Trim();
        return db.ReportTemplates.AnyAsync(t => t.IsActive && t.Id != except && (t.NameEn.ToLower() == en || t.NameAr == ar), ct);
    }

    // ── mapping (also used by the report reads) ──

    private async Task<ReportTemplateDetail> ToDetailAsync(ReportTemplate t, CancellationToken ct)
    {
        var types = await TypesAsync(db, [t.ReportTypeId], ct);
        var refs = await StepRefsAsync(db, t.Steps, ct);
        var reports = await db.Reports.CountAsync(r => r.TemplateId == t.Id, ct);
        var version = await db.ReportTemplates.AsNoTracking().Where(x => x.Id == t.Id).Select(x => x.Version).FirstOrDefaultAsync(ct);
        return new ReportTemplateDetail(t.Id, t.NameEn, t.NameAr, t.Description, types[t.ReportTypeId], t.RequiredAttachments, t.IsActive,
            t.TemplateVersion, Sections(t), Steps(t, refs), reports, version);
    }

    public sealed record StepRefs(IReadOnlyDictionary<Guid, LabeledOption> Roles, IReadOnlyDictionary<Guid, UserReference> Users);

    public static async Task<StepRefs> StepRefsAsync(ApplicationDbContext db, IEnumerable<ReportTemplateStep> steps, CancellationToken ct)
    {
        var list = steps.ToList();
        var roleIds = list.Where(s => s.RoleId is not null).Select(s => s.RoleId!.Value).Distinct().ToList();
        var roles = roleIds.Count == 0 ? new Dictionary<Guid, LabeledOption>()
            : await db.Roles.AsNoTracking().Where(r => roleIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => new LabeledOption(r.Name ?? "", r.NameEn, r.NameAr), ct);
        var users = await People.RefsAsync(db, list.Where(s => s.UserId is not null).Select(s => s.UserId!.Value), ct);
        return new StepRefs(roles, users);
    }

    public static IReadOnlyList<ReportTemplateSectionDto> Sections(ReportTemplate t) => [.. t.Sections.OrderBy(s => s.Position)
        .Select(s => new ReportTemplateSectionDto(s.Key, s.TitleEn, s.TitleAr, s.Kind, s.IsRequired, s.Guidance, s.DefaultText))];

    public static IReadOnlyList<ReportStepDto> Steps(ReportTemplate t, StepRefs refs) => [.. t.Steps.OrderBy(s => s.Position)
        .Select(s => new ReportStepDto(s.Position, s.NameEn, s.NameAr, s.RoleId is { } r ? refs.Roles.GetValueOrDefault(r) : null,
            s.UserId is { } u ? refs.Users.GetValueOrDefault(u) : null))];

    public static async Task<Dictionary<Guid, CategoryRef>> TypesAsync(ApplicationDbContext db, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        var found = list.Count == 0 ? [] : await db.LookupItems.AsNoTracking().Where(l => list.Contains(l.Id))
            .ToDictionaryAsync(l => l.Id, l => new CategoryRef(l.Id, l.Code, l.NameEn, l.NameAr, l.Color, l.IsActive), ct);
        foreach (var id in list.Where(i => !found.ContainsKey(i)))
            found[id] = new CategoryRef(id, "", "", "", null, false);
        return found;
    }
}

/// <summary>Report settings (03-design §18): <c>configuration.manage</c>.</summary>
internal sealed class ReportSettingsService(
    ApplicationDbContext db, ICurrentUser currentUser, ReportSettingsStore store, IAuditService audit, TimeProvider time) : IReportSettingsService
{
    public async Task<ReportSettingsDto> GetAsync(CancellationToken ct = default)
    {
        var s = await db.ReportSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == ReportSettings.SingletonId, ct) ?? ReportSettings.Default();
        UserReference? by = null;
        if (s.UpdatedById is { } id)
            by = (await People.RefsAsync(db, [id], ct)).GetValueOrDefault(id);
        return new ReportSettingsDto(s.DecisionDays, s.DueSoonDays, s.MaxAttachmentsPerReport, by, s.UpdatedAtUtc);
    }

    public async Task<Result<ReportSettingsDto>> UpdateAsync(UpdateReportSettingsRequest r, CancellationToken ct = default)
    {
        if (!ReportSettings.InRange(r.DecisionDays, r.DueSoonDays, r.MaxAttachmentsPerReport)) return ReportErrors.SettingsInvalid;
        var row = await db.ReportSettings.FirstOrDefaultAsync(x => x.Id == ReportSettings.SingletonId, ct);
        if (row is null)
        {
            row = ReportSettings.Default();
            db.ReportSettings.Add(row);
        }
        var before = await GetAsync(ct);
        row.Update(r.DecisionDays, r.DueSoonDays, r.MaxAttachmentsPerReport, currentUser.UserId, time.GetUtcNow().UtcDateTime);
        await audit.LogAsync(AuditAction.ReportSettingsChanged, AuditOutcome.Success, "ReportSettings", "1", "Changed report settings.",
            oldValues: before with { UpdatedBy = null, UpdatedAt = null }, newValues: r, ct: ct);
        store.Invalidate();
        return await GetAsync(ct);
    }
}
