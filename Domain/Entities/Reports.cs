using Domain.Constants;
using Domain.Errors;

namespace Domain.Entities;

// ── templates ───────────────────────────────────────────────────────────────

/// <summary>A section of a template (03-design §9). Copied into each new report.</summary>
public sealed record ReportSectionSpec(string Key, string TitleEn, string TitleAr, string Kind, bool IsRequired, string? Guidance, string? DefaultText);

/// <summary>An approval step of a template (09 AP1): a role or one named user.</summary>
public sealed record ReportStepSpec(string NameEn, string NameAr, Guid? RoleId, Guid? UserId);

/// <summary>A report template (feature 09, 03-design §9 + 09 §4). Reports copy it; they never read it again (RP6).</summary>
public sealed class ReportTemplate
{
    private readonly List<ReportTemplateSection> _sections = [];
    private readonly List<ReportTemplateStep> _steps = [];

    public Guid Id { get; private set; }
    public string NameEn { get; private set; } = string.Empty;
    public string NameAr { get; private set; } = string.Empty;
    public string? Description { get; private set; }
    public Guid ReportTypeId { get; private set; }
    public string[] RequiredAttachments { get; private set; } = [];
    public bool IsActive { get; private set; } = true;
    public int TemplateVersion { get; private set; } = 1;
    public Guid CreatedById { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public Guid? UpdatedById { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }
    public uint Version { get; private set; }

    public IReadOnlyList<ReportTemplateSection> Sections => _sections;
    public IReadOnlyList<ReportTemplateStep> Steps => _steps;

    private ReportTemplate() { }

    public static ReportTemplate Create(string nameEn, string nameAr, string? description, Guid reportTypeId, IEnumerable<string> requiredAttachments,
        IReadOnlyList<ReportSectionSpec> sections, IReadOnlyList<ReportStepSpec> steps, bool active, Guid by, DateTime nowUtc)
    {
        var t = new ReportTemplate { Id = Guid.CreateVersion7(), IsActive = active, CreatedById = by, CreatedAtUtc = nowUtc };
        t.Fill(nameEn, nameAr, description, reportTypeId, requiredAttachments, sections, steps);
        return t;
    }

    /// <summary>Replace everything (PUT); <see cref="TemplateVersion"/> + 1. Existing reports are not touched (AP1).</summary>
    public void Replace(string nameEn, string nameAr, string? description, Guid reportTypeId, IEnumerable<string> requiredAttachments,
        IReadOnlyList<ReportSectionSpec> sections, IReadOnlyList<ReportStepSpec> steps, Guid by, DateTime nowUtc)
    {
        _sections.Clear();
        _steps.Clear();
        Fill(nameEn, nameAr, description, reportTypeId, requiredAttachments, sections, steps);
        TemplateVersion++;
        UpdatedById = by;
        UpdatedAtUtc = nowUtc;
    }

    public void SetActive(bool active, Guid by, DateTime nowUtc)
    {
        IsActive = active;
        UpdatedById = by;
        UpdatedAtUtc = nowUtc;
    }

    private void Fill(string nameEn, string nameAr, string? description, Guid reportTypeId, IEnumerable<string> requiredAttachments,
        IReadOnlyList<ReportSectionSpec> sections, IReadOnlyList<ReportStepSpec> steps)
    {
        NameEn = nameEn.Trim();
        NameAr = nameAr.Trim();
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        ReportTypeId = reportTypeId;
        RequiredAttachments = [.. requiredAttachments.Select(a => a.Trim()).Where(a => a.Length > 0).Distinct()];
        short position = 1;
        foreach (var s in sections)
            _sections.Add(ReportTemplateSection.Create(Id, position++, s));
        position = 1;
        foreach (var s in steps)
            _steps.Add(ReportTemplateStep.Create(Id, position++, s));
    }
}

public sealed class ReportTemplateSection
{
    public Guid Id { get; private set; }
    public Guid TemplateId { get; private set; }
    public short Position { get; private set; }
    public string Key { get; private set; } = string.Empty;
    public string TitleEn { get; private set; } = string.Empty;
    public string TitleAr { get; private set; } = string.Empty;
    public string Kind { get; private set; } = ReportSectionKinds.Text;
    public bool IsRequired { get; private set; }
    public string? Guidance { get; private set; }
    public string? DefaultText { get; private set; }

    private ReportTemplateSection() { }

    internal static ReportTemplateSection Create(Guid templateId, short position, ReportSectionSpec s) => new()
    {
        Id = Guid.CreateVersion7(), TemplateId = templateId, Position = position, Key = s.Key, TitleEn = s.TitleEn.Trim(), TitleAr = s.TitleAr.Trim(),
        Kind = s.Kind, IsRequired = s.IsRequired, Guidance = Report.Clean(s.Guidance),
        DefaultText = s.Kind == ReportSectionKinds.Recommendations ? null : Report.Clean(s.DefaultText),
    };

    public ReportSectionSpec ToSpec() => new(Key, TitleEn, TitleAr, Kind, IsRequired, Guidance, DefaultText);
}

public sealed class ReportTemplateStep
{
    public Guid Id { get; private set; }
    public Guid TemplateId { get; private set; }
    public short Position { get; private set; }
    public string NameEn { get; private set; } = string.Empty;
    public string NameAr { get; private set; } = string.Empty;
    public Guid? RoleId { get; private set; }
    public Guid? UserId { get; private set; }

    private ReportTemplateStep() { }

    internal static ReportTemplateStep Create(Guid templateId, short position, ReportStepSpec s) => new()
    {
        Id = Guid.CreateVersion7(), TemplateId = templateId, Position = position, NameEn = s.NameEn.Trim(), NameAr = s.NameAr.Trim(),
        RoleId = s.RoleId, UserId = s.UserId,
    };

    public ReportStepSpec ToSpec() => new(NameEn, NameAr, RoleId, UserId);
}

// ── reports ─────────────────────────────────────────────────────────────────

/// <summary>What a new report is made of. The service has already checked people, levels and permissions.</summary>
public sealed record ReportDraft(
    string Title, string? AddressedTo, Guid ReportTypeId, Guid? TemplateId, int? TemplateVersion, Guid? WorkItemId, Guid? TaskId,
    Guid AuthorId, string Level, string EffectiveLevel, DateOnly? DueDate, IReadOnlyList<ReportSectionSpec> Sections,
    IReadOnlyList<ReportStepSpec> Steps, IReadOnlyCollection<Guid> ContributorIds);

/// <summary>
/// A report (feature 09). Live content in <see cref="Sections"/> and <see cref="Recommendations"/> is editable in draft only;
/// submit freezes a snapshot (<see cref="ReportVersion"/>). Approval is the basic step chain of 09: steps in order, one
/// approver each, approve or return. State changes return <see cref="Result"/>; services add activity, notifications,
/// pending actions and audit around them.
/// </summary>
public sealed class Report
{
    private readonly List<ReportPerson> _people = [];
    private readonly List<ReportSection> _sections = [];
    private readonly List<ReportRecommendation> _recommendations = [];
    private readonly List<ReportApprovalStep> _steps = [];

    public Guid Id { get; private set; }
    public string Reference { get; private set; } = string.Empty;
    public int ReferenceYear { get; private set; }
    public int ReferenceNumber { get; private set; }
    public string Title { get; private set; } = string.Empty;
    public string? AddressedTo { get; private set; }
    public Guid ReportTypeId { get; private set; }
    public Guid? TemplateId { get; private set; }
    public int? TemplateVersion { get; private set; }
    public Guid? WorkItemId { get; private set; }
    public Guid? TaskId { get; private set; }
    public Guid AuthorId { get; private set; }
    public string Level { get; private set; } = Confidentiality.Internal;
    public string EffectiveLevel { get; private set; } = Confidentiality.Internal;
    public string Status { get; private set; } = ReportStatuses.Draft;
    public int VersionNumber { get; private set; } = 1;
    public short Round { get; private set; }
    public short ReturnsCount { get; private set; }
    public short? CurrentStep { get; private set; }
    public int? ApprovedVersion { get; private set; }
    public DateOnly? DueDate { get; private set; }
    public DateOnly? IssuedOn { get; private set; }
    public Guid? IssuedById { get; private set; }
    public string? StatusReason { get; private set; }
    public Guid CreatedById { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }
    public DateTime? ArchivedAtUtc { get; private set; }
    public Guid? ArchivedById { get; private set; }
    public string? ArchiveReason { get; private set; }

    /// <summary>PostgreSQL <c>xmin</c>: optimistic concurrency of the header.</summary>
    public uint Version { get; private set; }

    public IReadOnlyList<ReportPerson> People => _people;
    public IReadOnlyList<ReportSection> Sections => _sections;
    public IReadOnlyList<ReportRecommendation> Recommendations => _recommendations;
    public IReadOnlyList<ReportApprovalStep> ApprovalSteps => _steps;

    public bool IsArchived => ArchivedAtUtc is not null;
    public bool IsOpen => ReportStatuses.IsOpen(Status);
    public bool HasSteps => _steps.Count > 0;

    /// <summary>A revision draft: version n+1 of a report that already had an approved version (Q14, Q15).</summary>
    public bool IsRevision => ApprovedVersion is not null && Status is ReportStatuses.Draft or ReportStatuses.InApproval;

    public ReportApprovalStep? Current => CurrentStep is { } p ? _steps.FirstOrDefault(s => s.Position == p) : null;

    private Report() { }

    public static Report Create(int year, int number, ReportDraft d, Guid by, DateTime nowUtc)
    {
        var r = new Report
        {
            Id = Guid.CreateVersion7(), ReferenceYear = year, ReferenceNumber = number, Reference = FormatReference(year, number),
            Title = d.Title.Trim(), AddressedTo = Clean(d.AddressedTo), ReportTypeId = d.ReportTypeId, TemplateId = d.TemplateId,
            TemplateVersion = d.TemplateVersion, WorkItemId = d.WorkItemId, TaskId = d.TaskId, AuthorId = d.AuthorId,
            Level = d.Level, EffectiveLevel = d.EffectiveLevel, DueDate = d.DueDate, CreatedById = by, CreatedAtUtc = nowUtc,
        };
        r._people.Add(ReportPerson.Create(r.Id, d.AuthorId, ReportPersonRoles.Author, by, nowUtc));
        foreach (var c in d.ContributorIds.Distinct().Where(c => c != d.AuthorId))
            r._people.Add(ReportPerson.Create(r.Id, c, ReportPersonRoles.Contributor, by, nowUtc));
        short position = 1;
        foreach (var s in d.Sections)
            r._sections.Add(ReportSection.Create(r.Id, position++, s, s.Kind == ReportSectionKinds.Text ? s.DefaultText : null));
        position = 1;
        foreach (var s in d.Steps)
            r._steps.Add(ReportApprovalStep.Create(r.Id, position++, s));
        return r;
    }

    public static string FormatReference(int year, int number) =>
        $"RPT-{year}-{number.ToString("0000", System.Globalization.CultureInfo.InvariantCulture)}";

    internal static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    // ── who ──

    public bool IsAuthor(Guid userId) => AuthorId == userId;
    public bool IsContributor(Guid userId) => _people.Any(p => p.UserId == userId && p.Role == ReportPersonRoles.Contributor);
    public bool IsPerson(Guid userId) => _people.Any(p => p.UserId == userId);
    public bool IsWriter(Guid userId) => IsAuthor(userId) || IsContributor(userId);
    public bool IsCurrentApprover(Guid userId) => Status == ReportStatuses.InApproval && Current?.ApproverId == userId;
    public IEnumerable<Guid> Writers() => _people.Where(p => p.Role is ReportPersonRoles.Author or ReportPersonRoles.Contributor).Select(p => p.UserId);
    public IEnumerable<Guid> Contributors() => _people.Where(p => p.Role == ReportPersonRoles.Contributor).Select(p => p.UserId);
    public IEnumerable<Guid> Readers() => _people.Where(p => p.Role == ReportPersonRoles.Reader).Select(p => p.UserId);

    // ── guards ──

    public Result CanEdit() => IsArchived ? ReportErrors.Archived : Status == ReportStatuses.Draft ? Result.Success() : ReportErrors.InvalidState;

    private Result NotArchived() => IsArchived ? ReportErrors.Archived : Result.Success();

    // ── header and content ──

    public Result UpdateHeader(string title, string? addressedTo, Guid reportTypeId, DateOnly? dueDate, DateTime nowUtc)
    {
        var ok = CanEdit();
        if (ok.IsFailure) return ok;
        Title = title.Trim();
        AddressedTo = Clean(addressedTo);
        ReportTypeId = reportTypeId;
        DueDate = dueDate;
        Touch(nowUtc);
        return Result.Success();
    }

    /// <summary>The full ordered list (PUT). Rows with a known id keep their id (and follow-up link); others are new; missing ones leave the live version.</summary>
    public Result ReplaceRecommendations(IReadOnlyList<(Guid? Id, string Text)> rows, DateTime nowUtc)
    {
        var ok = CanEdit();
        if (ok.IsFailure) return ok;
        if (!_sections.Any(s => s.Kind == ReportSectionKinds.Recommendations)) return ReportErrors.NoRecommendationsSection;
        var keep = rows.Where(r => r.Id is not null).Select(r => r.Id!.Value).ToHashSet();
        foreach (var rec in _recommendations.Where(r => r.Position is not null && !keep.Contains(r.Id)).ToList())
        {
            if (rec.FirstVersion == VersionNumber && rec.FollowUpTaskId is null) _recommendations.Remove(rec);
            else rec.Leave(VersionNumber - 1);
        }
        short position = 1;
        foreach (var (id, text) in rows)
        {
            var existing = id is { } x ? _recommendations.FirstOrDefault(r => r.Id == x) : null;
            if (id is not null && existing is null) return ReportErrors.RecommendationNotFound;
            if (existing is null) _recommendations.Add(ReportRecommendation.Create(Id, position, text, VersionNumber));
            else existing.Place(position, text);
            position++;
        }
        Touch(nowUtc);
        return Result.Success();
    }

    public IReadOnlyList<ReportRecommendation> LiveRecommendations() =>
        [.. _recommendations.Where(r => r.Position is not null).OrderBy(r => r.Position)];

    /// <summary>Required text sections with no text, and a required recommendations section with no rows (submit check).</summary>
    public IReadOnlyList<string> EmptyRequiredSections() =>
        [.. _sections.Where(s => s.IsRequired && (s.Kind == ReportSectionKinds.Recommendations
            ? !_recommendations.Any(r => r.Position is not null)
            : string.IsNullOrWhiteSpace(s.Body))).OrderBy(s => s.Position).Select(s => s.Key)];

    public int BodyLength() => _sections.Sum(s => s.Body?.Length ?? 0);

    // ── people ──

    public Result SetPeople(IReadOnlyCollection<Guid> contributors, IReadOnlyCollection<Guid> readers, Guid by, DateTime nowUtc)
    {
        var ok = NotArchived();
        if (ok.IsFailure) return ok;
        if (Status == ReportStatuses.Cancelled) return ReportErrors.InvalidState;
        if (contributors.Contains(AuthorId) || readers.Contains(AuthorId)) return ReportErrors.PeopleInvalid;
        if (_steps.Any(s => s.ApproverId is { } a && contributors.Contains(a)) && Status == ReportStatuses.InApproval) return ReportErrors.ApproverInvalid;
        _people.RemoveAll(p => p.Role != ReportPersonRoles.Author);
        foreach (var c in contributors.Distinct())
            _people.Add(ReportPerson.Create(Id, c, ReportPersonRoles.Contributor, by, nowUtc));
        foreach (var r in readers.Distinct().Where(r => !contributors.Contains(r)))
            _people.Add(ReportPerson.Create(Id, r, ReportPersonRoles.Reader, by, nowUtc));
        Touch(nowUtc);
        return Result.Success();
    }

    /// <summary>Adds readers only (distribution, routing). Existing people keep their role.</summary>
    public void AddReaders(IEnumerable<Guid> users, Guid by, DateTime nowUtc)
    {
        foreach (var u in users.Distinct().Where(u => !IsPerson(u)))
            _people.Add(ReportPerson.Create(Id, u, ReportPersonRoles.Reader, by, nowUtc));
    }

    public Result ChangeAuthor(Guid newAuthor, Guid by, DateTime nowUtc)
    {
        var ok = NotArchived();
        if (ok.IsFailure) return ok;
        if (Status == ReportStatuses.Cancelled) return ReportErrors.InvalidState;
        if (newAuthor == AuthorId) return ReportErrors.SameAuthor;
        if (Status == ReportStatuses.InApproval && _steps.Any(s => s.ApproverId == newAuthor)) return ReportErrors.ApproverInvalid;
        var old = AuthorId;
        _people.RemoveAll(p => p.UserId == newAuthor || p.UserId == old);
        _people.Add(ReportPerson.Create(Id, newAuthor, ReportPersonRoles.Author, by, nowUtc));
        _people.Add(ReportPerson.Create(Id, old, ReportPersonRoles.Reader, by, nowUtc));
        AuthorId = newAuthor;
        Touch(nowUtc);
        return Result.Success();
    }

    /// <summary>Raise the report's own level (Q6: stricter only). <paramref name="itemLevel"/> = the work item's level, if any.</summary>
    public Result RaiseLevel(string level, string? itemLevel, DateTime nowUtc)
    {
        var ok = NotArchived();
        if (ok.IsFailure) return ok;
        if (Status == ReportStatuses.Cancelled) return ReportErrors.InvalidState;
        if (Confidentiality.Level(level) <= Confidentiality.Level(Level)) return ReportErrors.LevelLower;
        Level = level;
        SyncEffectiveLevel(itemLevel);
        Touch(nowUtc);
        return Result.Success();
    }

    /// <summary>Effective = the stricter of own and item level (RP2). Returns true when it changed.</summary>
    public bool SyncEffectiveLevel(string? itemLevel)
    {
        var effective = itemLevel is not null && Confidentiality.Level(itemLevel) > Confidentiality.Level(Level) ? itemLevel : Level;
        if (effective == EffectiveLevel) return false;
        EffectiveLevel = effective;
        return true;
    }

    // ── approval (09) ──

    /// <summary>Submit (09 AP2): approvers by step position. Starts at step 1, round + 1.</summary>
    public Result Submit(IReadOnlyDictionary<short, Guid> approvers, DateTime nowUtc)
    {
        var ok = CanEdit();
        if (ok.IsFailure) return ok;
        if (!HasSteps) return ReportErrors.NoSteps;
        foreach (var step in _steps)
        {
            var who = step.UserId ?? (approvers.TryGetValue(step.Position, out var a) ? a : (Guid?)null);
            if (who is null) return ReportErrors.ApproverRequired;
            if (IsWriter(who.Value)) return ReportErrors.SelfDecision;
            step.SetApprover(who.Value);
        }
        Status = ReportStatuses.InApproval;
        CurrentStep = _steps.Min(s => s.Position);
        Round++;
        StatusReason = null;
        Touch(nowUtc);
        return Result.Success();
    }

    /// <summary>
    /// Approve without approval: a template without steps (09 §3), or <paramref name="skipSteps"/> when the department manager
    /// submits (feature 11, 09 §4).
    /// </summary>
    public Result Finalise(DateTime nowUtc, bool skipSteps = false)
    {
        var ok = CanEdit();
        if (ok.IsFailure) return ok;
        if (HasSteps && !skipSteps) return ReportErrors.HasSteps;
        Round++;
        Approve(nowUtc);
        return Result.Success();
    }

    /// <summary>The current approver approves: next step, or approved when it was the last (AP4, AP5). Returns true when the report is now approved.</summary>
    public Result<bool> ApproveStep(Guid by, DateTime nowUtc, bool anyDecider = false)
    {
        if (IsArchived) return ReportErrors.Archived;
        if (Status != ReportStatuses.InApproval) return ReportErrors.InvalidState;
        if (!anyDecider && !IsCurrentApprover(by)) return ReportErrors.NotApprover;
        var next = _steps.Where(s => s.Position > CurrentStep).OrderBy(s => s.Position).FirstOrDefault();
        if (next is not null)
        {
            CurrentStep = next.Position;
            Touch(nowUtc);
            return false;
        }
        Approve(nowUtc);
        return true;
    }

    private void Approve(DateTime nowUtc)
    {
        Status = ReportStatuses.Approved;
        CurrentStep = null;
        ApprovedVersion = VersionNumber;
        IssuedOn = null;
        IssuedById = null;
        Touch(nowUtc);
    }

    /// <summary>Return for changes (AP5): back to draft; the next submit starts at step 1.</summary>
    public Result ReturnForChanges(Guid by, DateTime nowUtc, bool anyDecider = false)
    {
        if (IsArchived) return ReportErrors.Archived;
        if (Status != ReportStatuses.InApproval) return ReportErrors.InvalidState;
        if (!anyDecider && !IsCurrentApprover(by)) return ReportErrors.NotApprover;
        Status = ReportStatuses.Draft;
        CurrentStep = null;
        ReturnsCount++;
        Touch(nowUtc);
        return Result.Success();
    }

    /// <summary>Recall (AP6): the author takes a submitted report back to draft.</summary>
    public Result Recall(DateTime nowUtc)
    {
        if (IsArchived) return ReportErrors.Archived;
        if (Status != ReportStatuses.InApproval) return ReportErrors.InvalidState;
        Status = ReportStatuses.Draft;
        CurrentStep = null;
        Touch(nowUtc);
        return Result.Success();
    }

    /// <summary>Change the approver of the current step (AP7). Returns the previous approver.</summary>
    public Result<Guid?> ChangeApprover(Guid approverId, DateTime nowUtc)
    {
        if (IsArchived) return ReportErrors.Archived;
        if (Status != ReportStatuses.InApproval || Current is not { } step) return ReportErrors.InvalidState;
        if (IsWriter(approverId)) return ReportErrors.SelfDecision;
        if (step.ApproverId == approverId) return ReportErrors.SameApprover;
        var old = step.ApproverId;
        step.SetApprover(approverId);
        Touch(nowUtc);
        return old;
    }

    /// <summary>Revise (RP5): version n+1 as a draft; version n stays in force (Q14).</summary>
    public Result Revise(string reason, DateTime nowUtc)
    {
        if (IsArchived) return ReportErrors.Archived;
        if (Status is not (ReportStatuses.Approved or ReportStatuses.Issued)) return ReportErrors.InvalidState;
        VersionNumber++;
        Round = 0;
        ReturnsCount = 0;
        Status = ReportStatuses.Draft;
        StatusReason = reason.Trim();
        foreach (var s in _steps) s.SetApprover(null);
        Touch(nowUtc);
        return Result.Success();
    }

    /// <summary>
    /// Discard a revision draft (Q15): back to the version in force. The caller restores the live rows from that snapshot.
    /// </summary>
    public Result DiscardRevision(DateTime nowUtc)
    {
        if (IsArchived) return ReportErrors.Archived;
        if (!IsRevision) return ReportErrors.InvalidState;
        VersionNumber = ApprovedVersion!.Value;
        Status = IssuedOn is null ? ReportStatuses.Approved : ReportStatuses.Issued;
        CurrentStep = null;
        StatusReason = null;
        foreach (var s in _steps) s.SetApprover(null);
        Touch(nowUtc);
        return Result.Success();
    }

    /// <summary>Restore the header from a version snapshot (discard revision). The level is never lowered (Q6).</summary>
    public void RestoreHeader(string title, string? addressedTo, Guid reportTypeId)
    {
        Title = title.Trim();
        AddressedTo = Clean(addressedTo);
        ReportTypeId = reportTypeId;
    }

    /// <summary>Restore live rows from a version snapshot (discard revision).</summary>
    public void RestoreContent(IReadOnlyDictionary<string, string?> bodies, IReadOnlyList<(Guid Id, string Text)> recommendations, int version)
    {
        foreach (var s in _sections)
            if (bodies.TryGetValue(s.Key, out var body)) s.Restore(body);
        var keep = recommendations.Select(r => r.Id).ToHashSet();
        foreach (var rec in _recommendations.Where(r => r.FirstVersion > version).ToList())
            if (rec.FollowUpTaskId is null) _recommendations.Remove(rec);
        foreach (var rec in _recommendations.Where(r => !keep.Contains(r.Id) && r.Position is not null)) rec.Leave(version);
        short position = 1;
        foreach (var (id, text) in recommendations)
            _recommendations.FirstOrDefault(r => r.Id == id)?.Place(position++, text);
    }

    public Result Issue(DateOnly issuedOn, Guid by, DateTime nowUtc)
    {
        if (IsArchived) return ReportErrors.Archived;
        if (Status != ReportStatuses.Approved) return ReportErrors.InvalidState;
        Status = ReportStatuses.Issued;
        IssuedOn = issuedOn;
        IssuedById = by;
        Touch(nowUtc);
        return Result.Success();
    }

    /// <summary>Cancel (Q15): only a report never approved. A revision draft is discarded instead.</summary>
    public Result Cancel(string reason, DateTime nowUtc)
    {
        if (IsArchived) return ReportErrors.Archived;
        if (!IsOpen) return ReportErrors.InvalidState;
        if (ApprovedVersion is not null) return ReportErrors.UseDiscardRevision;
        Status = ReportStatuses.Cancelled;
        CurrentStep = null;
        StatusReason = reason.Trim();
        Touch(nowUtc);
        return Result.Success();
    }

    // ── archive (Q30 / V7: same as work items) ──

    public bool CanArchive => !IsArchived && Status is ReportStatuses.Issued or ReportStatuses.Cancelled;

    public Result Archive(Guid by, string reason, DateTime nowUtc)
    {
        if (!CanArchive) return ReportErrors.ArchiveNotAllowed;
        ArchivedAtUtc = nowUtc;
        ArchivedById = by;
        ArchiveReason = reason.Trim();
        return Result.Success();
    }

    public Result Unarchive(DateTime nowUtc)
    {
        if (!IsArchived) return ReportErrors.NotArchived;
        ArchivedAtUtc = null;
        ArchivedById = null;
        ArchiveReason = null;
        Touch(nowUtc);
        return Result.Success();
    }

    public DateOnly? DeleteAvailableFrom(int daysAfterArchive) =>
        ArchivedAtUtc is { } at ? DateOnly.FromDateTime(at.AddDays(daysAfterArchive)) : null;

    public void ClearTask() => TaskId = null;

    public void Touch(DateTime nowUtc) => UpdatedAtUtc = nowUtc;
}

public sealed class ReportPerson
{
    public Guid ReportId { get; private set; }
    public Guid UserId { get; private set; }
    public string Role { get; private set; } = ReportPersonRoles.Contributor;
    public Guid AddedById { get; private set; }
    public DateTime AddedAtUtc { get; private set; }

    private ReportPerson() { }

    internal static ReportPerson Create(Guid reportId, Guid userId, string role, Guid by, DateTime nowUtc) => new()
    {
        ReportId = reportId, UserId = userId, Role = role, AddedById = by, AddedAtUtc = nowUtc,
    };
}

/// <summary>One live section (03-design §8). Its own <c>xmin</c> lets two people edit different sections at once (Q17).</summary>
public sealed class ReportSection
{
    public Guid Id { get; private set; }
    public Guid ReportId { get; private set; }
    public short Position { get; private set; }
    public string Key { get; private set; } = string.Empty;
    public string TitleEn { get; private set; } = string.Empty;
    public string TitleAr { get; private set; } = string.Empty;
    public string Kind { get; private set; } = ReportSectionKinds.Text;
    public bool IsRequired { get; private set; }
    public string? Guidance { get; private set; }
    public string? Body { get; private set; }
    public Guid? UpdatedById { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }
    public uint Version { get; private set; }

    private ReportSection() { }

    internal static ReportSection Create(Guid reportId, short position, ReportSectionSpec s, string? body) => new()
    {
        Id = Guid.CreateVersion7(), ReportId = reportId, Position = position, Key = s.Key, TitleEn = s.TitleEn, TitleAr = s.TitleAr,
        Kind = s.Kind, IsRequired = s.IsRequired, Guidance = s.Guidance, Body = string.IsNullOrWhiteSpace(body) ? null : body,
    };

    public void Save(string? body, Guid by, DateTime nowUtc)
    {
        Body = string.IsNullOrWhiteSpace(body) ? null : body;
        UpdatedById = by;
        UpdatedAtUtc = nowUtc;
    }

    internal void Restore(string? body) => Body = body;
}

/// <summary>A recommendation row (03-design §9). The id is stable across versions so a follow-up task stays linked.</summary>
public sealed class ReportRecommendation
{
    public Guid Id { get; private set; }
    public Guid ReportId { get; private set; }
    public short? Position { get; private set; }
    public string Text { get; private set; } = string.Empty;
    public int FirstVersion { get; private set; }
    public int? LastVersion { get; private set; }
    public Guid? FollowUpTaskId { get; private set; }
    public Guid? FollowUpById { get; private set; }
    public DateTime? FollowUpAtUtc { get; private set; }

    private ReportRecommendation() { }

    internal static ReportRecommendation Create(Guid reportId, short position, string text, int version) => new()
    {
        Id = Guid.CreateVersion7(), ReportId = reportId, Position = position, Text = text.Trim(), FirstVersion = version,
    };

    internal void Place(short position, string text)
    {
        Position = position;
        Text = text.Trim();
        LastVersion = null;
    }

    internal void Leave(int lastVersion)
    {
        Position = null;
        LastVersion = lastVersion;
    }

    public void LinkFollowUp(Guid taskId, Guid by, DateTime nowUtc)
    {
        FollowUpTaskId = taskId;
        FollowUpById = by;
        FollowUpAtUtc = nowUtc;
    }
}

/// <summary>An approval step of a report (09 §4), copied from the template at creation. The approver is picked at submit.</summary>
public sealed class ReportApprovalStep
{
    public Guid Id { get; private set; }
    public Guid ReportId { get; private set; }
    public short Position { get; private set; }
    public string NameEn { get; private set; } = string.Empty;
    public string NameAr { get; private set; } = string.Empty;
    public Guid? RoleId { get; private set; }
    public Guid? UserId { get; private set; }
    public Guid? ApproverId { get; private set; }

    private ReportApprovalStep() { }

    internal static ReportApprovalStep Create(Guid reportId, short position, ReportStepSpec s) => new()
    {
        Id = Guid.CreateVersion7(), ReportId = reportId, Position = position, NameEn = s.NameEn, NameAr = s.NameAr, RoleId = s.RoleId, UserId = s.UserId,
    };

    internal void SetApprover(Guid? approverId) => ApproverId = approverId;
}

/// <summary>A frozen version (03-design §8). The snapshot can't change once approved (code + DB trigger, Q18).</summary>
public sealed class ReportVersion
{
    public Guid ReportId { get; private set; }
    public int VersionNumber { get; private set; }
    public string Status { get; private set; } = ReportVersionStatuses.Submitted;
    public string Snapshot { get; private set; } = "{}";
    public string? RevisionReason { get; private set; }
    public short Rounds { get; private set; }
    public short Returns { get; private set; }
    public DateTime SubmittedAtUtc { get; private set; }
    public Guid SubmittedById { get; private set; }
    public DateTime? ApprovedAtUtc { get; private set; }
    public Guid? ApprovedById { get; private set; }
    public DateOnly? IssuedOn { get; private set; }

    public bool IsApproved => ApprovedAtUtc is not null;

    private ReportVersion() { }

    public static ReportVersion Create(Guid reportId, int version, string snapshot, string? reason, short rounds, short returns, Guid by, DateTime nowUtc) => new()
    {
        ReportId = reportId, VersionNumber = version, Snapshot = snapshot, RevisionReason = reason, Rounds = rounds, Returns = returns,
        SubmittedAtUtc = nowUtc, SubmittedById = by,
    };

    /// <summary>Re-submission of the same version replaces the snapshot (refused once approved).</summary>
    public Result Resubmit(string snapshot, short rounds, short returns, Guid by, DateTime nowUtc)
    {
        if (IsApproved) return ReportErrors.VersionLocked;
        Snapshot = snapshot;
        Rounds = rounds;
        Returns = returns;
        Status = ReportVersionStatuses.Submitted;
        SubmittedAtUtc = nowUtc;
        SubmittedById = by;
        return Result.Success();
    }

    public void MarkApproved(Guid by, DateTime nowUtc)
    {
        Status = ReportVersionStatuses.Approved;
        ApprovedAtUtc = nowUtc;
        ApprovedById = by;
    }

    public void MarkSuperseded() => Status = ReportVersionStatuses.Superseded;
    public void MarkDiscarded() => Status = ReportVersionStatuses.Discarded;
    public void MarkReturned(short returns) => Returns = returns;
    public void MarkIssued(DateOnly issuedOn) => IssuedOn = issuedOn;
}

/// <summary>One row of the approval history (09 AP9).</summary>
public sealed class ReportApprovalHistory
{
    public Guid Id { get; private set; }
    public Guid ReportId { get; private set; }
    public int VersionNumber { get; private set; }
    public short? Position { get; private set; }
    public string Action { get; private set; } = ReportApprovalActions.Submitted;
    public Guid ActorId { get; private set; }
    public Guid? ApproverId { get; private set; }
    public string? Note { get; private set; }
    public DateTime OccurredAtUtc { get; private set; }

    private ReportApprovalHistory() { }

    public static ReportApprovalHistory Create(Guid reportId, int version, short? position, string action, Guid actorId, Guid? approverId, string? note,
        DateTime nowUtc) => new()
    {
        Id = Guid.CreateVersion7(), ReportId = reportId, VersionNumber = version, Position = position, Action = action, ActorId = actorId,
        ApproverId = approverId, Note = Report.Clean(note), OccurredAtUtc = nowUtc,
    };
}

public sealed class ReportActivity
{
    public Guid Id { get; private set; }
    public Guid ReportId { get; private set; }
    public string Kind { get; private set; } = string.Empty;
    public Guid? ActorId { get; private set; }
    public DateTime OccurredAtUtc { get; private set; }
    public string Data { get; private set; } = "{}";

    private ReportActivity() { }

    public static ReportActivity Create(Guid reportId, string kind, Guid? actorId, string data, DateTime nowUtc) => new()
    {
        Id = Guid.CreateVersion7(), ReportId = reportId, Kind = kind, ActorId = actorId, Data = data, OccurredAtUtc = nowUtc,
    };

    /// <summary>Section saves fold into one row per person per section per 10 minutes (03-design §15).</summary>
    public void Refresh(DateTime nowUtc) => OccurredAtUtc = nowUtc;
}

/// <summary>A plain comment on a report (Q22). Same rules as task comments.</summary>
public sealed class ReportComment
{
    public Guid Id { get; private set; }
    public Guid ReportId { get; private set; }
    public Guid AuthorId { get; private set; }
    public string? Body { get; private set; }
    public Guid[] MentionedUserIds { get; private set; } = [];
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? EditedAtUtc { get; private set; }
    public DateTime? DeletedAtUtc { get; private set; }

    public bool IsDeleted => DeletedAtUtc is not null;

    private ReportComment() { }

    public static ReportComment Create(Guid reportId, Guid authorId, string body, IEnumerable<Guid> mentions, DateTime nowUtc) => new()
    {
        Id = Guid.CreateVersion7(), ReportId = reportId, AuthorId = authorId, Body = body.Trim(), MentionedUserIds = [.. mentions.Distinct()], CreatedAtUtc = nowUtc,
    };

    public void Edit(string body, IEnumerable<Guid> mentions, DateTime nowUtc)
    {
        Body = body.Trim();
        MentionedUserIds = [.. mentions.Distinct()];
        EditedAtUtc = nowUtc;
    }

    public void Delete(DateTime nowUtc)
    {
        Body = null;
        MentionedUserIds = [];
        DeletedAtUtc = nowUtc;
    }
}

/// <summary>A file on a report. Same columns as <see cref="TaskAttachment"/>.</summary>
public sealed class ReportAttachment
{
    public Guid Id { get; private set; }
    public Guid ReportId { get; private set; }
    public string OriginalName { get; private set; } = string.Empty;
    public string Extension { get; private set; } = string.Empty;
    public string Kind { get; private set; } = string.Empty;
    public string ContentType { get; private set; } = string.Empty;
    public long SizeBytes { get; private set; }
    public string Sha256 { get; private set; } = string.Empty;
    public string StorageKey { get; private set; } = string.Empty;
    public string? Description { get; private set; }
    public string ScanStatus { get; private set; } = WorkItemAttachment.ScanClean;
    public string? ScanEngine { get; private set; }
    public DateTime? ScannedAtUtc { get; private set; }
    public Guid UploadedById { get; private set; }
    public DateTime UploadedAtUtc { get; private set; }
    public DateTime? RemovedAtUtc { get; private set; }
    public Guid? RemovedById { get; private set; }
    public string? RemovalReason { get; private set; }
    public DateTime? PurgedAtUtc { get; private set; }

    public bool IsRemoved => RemovedAtUtc is not null;

    private ReportAttachment() { }

    public static ReportAttachment Create(Guid id, Guid reportId, string originalName, string extension, string kind, string contentType, long size,
        string sha256, string storageKey, string? description, string scanStatus, string? scanEngine, Guid uploadedById, DateTime nowUtc) => new()
    {
        Id = id, ReportId = reportId, OriginalName = originalName, Extension = extension, Kind = kind, ContentType = contentType,
        SizeBytes = size, Sha256 = sha256, StorageKey = storageKey,
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
        ScanStatus = scanStatus, ScanEngine = scanEngine, ScannedAtUtc = scanStatus == WorkItemAttachment.ScanClean ? nowUtc : null,
        UploadedById = uploadedById, UploadedAtUtc = nowUtc,
    };

    public void Rename(string? name, string? description, bool changeDescription)
    {
        if (name is not null) OriginalName = name;
        if (changeDescription) Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
    }

    public void Remove(Guid by, string reason, DateTime nowUtc)
    {
        RemovedAtUtc = nowUtc;
        RemovedById = by;
        RemovalReason = reason.Trim();
    }

    public void Restore()
    {
        RemovedAtUtc = null;
        RemovedById = null;
        RemovalReason = null;
    }

    public void MarkPurged(DateTime nowUtc) => PurgedAtUtc = nowUtc;

    public void MarkScanned(string engine, DateTime nowUtc)
    {
        ScanStatus = WorkItemAttachment.ScanClean;
        ScanEngine = engine;
        ScannedAtUtc = nowUtc;
    }
}

/// <summary>The single report settings row (03-design §18, trimmed by 09 and V7).</summary>
public sealed class ReportSettings
{
    public const int SingletonId = 1;

    public int Id { get; private set; } = SingletonId;
    public short DecisionDays { get; private set; } = 3;
    public short DueSoonDays { get; private set; } = 3;
    public short MaxAttachmentsPerReport { get; private set; } = 30;
    public Guid? UpdatedById { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }

    public static ReportSettings Default() => new();

    public static bool InRange(int decisionDays, int dueSoonDays, int maxAttachments) =>
        decisionDays is >= 1 and <= 30 && dueSoonDays is >= 1 and <= 30 && maxAttachments is >= 1 and <= 100;

    public void Update(int decisionDays, int dueSoonDays, int maxAttachments, Guid by, DateTime nowUtc)
    {
        DecisionDays = (short)decisionDays;
        DueSoonDays = (short)dueSoonDays;
        MaxAttachmentsPerReport = (short)maxAttachments;
        UpdatedById = by;
        UpdatedAtUtc = nowUtc;
    }
}

/// <summary>A due-soon / overdue notice already sent for one due date (like tasks T16).</summary>
public sealed class ReportDeadlineNotice
{
    public const string DueSoon = "due_soon";
    public const string Overdue = "overdue";

    public Guid ReportId { get; private set; }
    public string Step { get; private set; } = DueSoon;
    public DateOnly DueDate { get; private set; }
    public DateTime SentAtUtc { get; private set; }

    private ReportDeadlineNotice() { }

    public static ReportDeadlineNotice Create(Guid reportId, string step, DateOnly dueDate, DateTime nowUtc) => new()
    {
        ReportId = reportId, Step = step, DueDate = dueDate, SentAtUtc = nowUtc,
    };
}
