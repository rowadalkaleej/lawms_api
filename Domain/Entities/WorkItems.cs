using Domain.Errors;

namespace Domain.Entities;

/// <summary>
/// A business subject the app's users work on (feature 05). One accountable owner, people on the item, a
/// confidentiality level, a lifecycle (03-design §5) and an archive flag (11 §3). State changes return
/// <see cref="Result"/>; the services add activity, notifications and audit around them.
/// </summary>
public sealed class WorkItem
{
    private readonly List<WorkItemPerson> _people = [];

    public Guid Id { get; private set; }
    public string Reference { get; private set; } = string.Empty;
    public int ReferenceYear { get; private set; }
    public int ReferenceNumber { get; private set; }
    public string Title { get; private set; } = string.Empty;
    public string? Description { get; private set; }
    public Guid CategoryId { get; private set; }
    public string Priority { get; private set; } = Priorities.Medium;
    public string Confidentiality { get; private set; } = Constants.Confidentiality.Internal;
    public string Status { get; private set; } = WorkItemStatuses.Open;
    public Guid OwnerId { get; private set; }
    public Guid CreatedById { get; private set; }
    public DateOnly StartDate { get; private set; }
    public DateOnly DueDate { get; private set; }
    public string? StatusReason { get; private set; }
    public string? Outcome { get; private set; }
    public string? ExceptionReason { get; private set; }
    public DateTime? ClosedAtUtc { get; private set; }
    public Guid? ClosedById { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }
    public DateTime? ArchivedAtUtc { get; private set; }
    public Guid? ArchivedById { get; private set; }
    public string? ArchiveReason { get; private set; }

    /// <summary>PostgreSQL <c>xmin</c> (A9): optimistic concurrency.</summary>
    public uint Version { get; private set; }

    public IReadOnlyList<WorkItemPerson> People => _people;

    public bool IsArchived => ArchivedAtUtc is not null;

    private WorkItem() { }

    public static WorkItem Create(
        int year, int number, string title, string? description, Guid categoryId, string priority, string confidentiality,
        Guid ownerId, Guid createdById, DateOnly startDate, DateOnly dueDate, DateTime nowUtc)
    {
        var item = new WorkItem
        {
            Id = Guid.CreateVersion7(),
            ReferenceYear = year,
            ReferenceNumber = number,
            Reference = FormatReference(year, number),
            Title = title.Trim(),
            Description = Clean(description),
            CategoryId = categoryId,
            Priority = priority,
            Confidentiality = confidentiality,
            OwnerId = ownerId,
            CreatedById = createdById,
            StartDate = startDate,
            DueDate = dueDate,
            CreatedAtUtc = nowUtc,
        };
        item.Put(createdById, WorkItemRoles.Creator, createdById, nowUtc);
        item.Put(ownerId, WorkItemRoles.Owner, createdById, nowUtc);
        return item;
    }

    public static string FormatReference(int year, int number) =>
        $"WI-{year}-{number.ToString(number > 9999 ? "00000" : "0000", System.Globalization.CultureInfo.InvariantCulture)}";

    // ── people ──

    public string? RoleOf(Guid userId) => _people.FirstOrDefault(p => p.UserId == userId)?.Role;

    public bool IsOnItem(Guid userId) => _people.Any(p => p.UserId == userId);

    public IEnumerable<Guid> PeopleWithRole(string role) => _people.Where(p => p.Role == role).Select(p => p.UserId);

    /// <summary>Adds the person, or raises their role when the new one is stronger. Returns true when something changed.</summary>
    private bool Put(Guid userId, string role, Guid addedBy, DateTime nowUtc)
    {
        var existing = _people.FirstOrDefault(p => p.UserId == userId);
        if (existing is null)
        {
            _people.Add(WorkItemPerson.Create(Id, userId, role, addedBy, nowUtc));
            return true;
        }
        if (WorkItemRoles.Strength(role) <= WorkItemRoles.Strength(existing.Role))
            return false;
        existing.SetRole(role);
        return true;
    }

    /// <summary>
    /// Replaces members and viewers (owner and creator stay). Someone listed in both is a member. Returns who was
    /// added and who was removed (removing a person who is also the creator only drops them back to creator).
    /// </summary>
    public (IReadOnlyList<Guid> Added, IReadOnlyList<Guid> Removed) SetPeople(
        IReadOnlyCollection<Guid> members, IReadOnlyCollection<Guid> viewers, Guid actor, DateTime nowUtc)
    {
        var wanted = new Dictionary<Guid, string>();
        foreach (var v in viewers) wanted[v] = WorkItemRoles.Viewer;
        foreach (var m in members) wanted[m] = WorkItemRoles.Member;
        wanted.Remove(OwnerId);

        var added = new List<Guid>();
        var removed = new List<Guid>();
        foreach (var p in _people.Where(p => p.Role is WorkItemRoles.Member or WorkItemRoles.Viewer).ToList())
        {
            if (wanted.TryGetValue(p.UserId, out var role))
            {
                if (role != p.Role) p.SetRole(role);
                continue;
            }
            removed.Add(p.UserId);
            if (p.UserId == CreatedById) p.SetRole(WorkItemRoles.Creator);
            else _people.Remove(p);
        }
        foreach (var (userId, role) in wanted)
        {
            var existing = _people.FirstOrDefault(p => p.UserId == userId);
            if (existing is null) { _people.Add(WorkItemPerson.Create(Id, userId, role, actor, nowUtc)); added.Add(userId); }
            else if (existing.Role == WorkItemRoles.Creator) { existing.SetRole(role); added.Add(userId); }
        }
        Touch(nowUtc);
        return (added, removed);
    }

    /// <summary>
    /// Adds people as members for a task or event of the item (feature 06, T4). Viewers and the creator are raised to
    /// member. Returns who was added or raised.
    /// </summary>
    public IReadOnlyList<Guid> AddMembers(IEnumerable<Guid> userIds, Guid actor, DateTime nowUtc)
    {
        var added = new List<Guid>();
        foreach (var userId in userIds.Distinct())
            if (Put(userId, WorkItemRoles.Member, actor, nowUtc))
                added.Add(userId);
        if (added.Count > 0) Touch(nowUtc);
        return added;
    }

    /// <summary>Removes the creator's access (Q4: allowed on restricted items, with a reason, audited).</summary>
    public bool RemoveCreatorAccess(DateTime nowUtc)
    {
        var p = _people.FirstOrDefault(x => x.UserId == CreatedById && x.Role == WorkItemRoles.Creator);
        if (p is null) return false;
        _people.Remove(p);
        Touch(nowUtc);
        return true;
    }

    /// <summary>Transfer (W7): the previous owner stays on as a member.</summary>
    public Result TransferTo(Guid newOwnerId, Guid actor, DateTime nowUtc)
    {
        if (IsArchived) return WorkItemErrors.Archived;
        if (WorkItemStatuses.IsFinished(Status)) return WorkItemErrors.InvalidTransition;
        if (newOwnerId == OwnerId) return WorkItemErrors.SameOwner;
        var previous = _people.First(p => p.UserId == OwnerId);
        previous.SetRole(WorkItemRoles.Member);
        var next = _people.FirstOrDefault(p => p.UserId == newOwnerId);
        if (next is null) _people.Add(WorkItemPerson.Create(Id, newOwnerId, WorkItemRoles.Owner, actor, nowUtc));
        else next.SetRole(WorkItemRoles.Owner);
        OwnerId = newOwnerId;
        Touch(nowUtc);
        return Result.Success();
    }

    // ── details ──

    public bool CanEdit => !IsArchived && !WorkItemStatuses.IsFinished(Status);

    public Result UpdateDetails(string title, string? description, Guid categoryId, string priority, DateOnly startDate,
        DateOnly dueDate, DateTime nowUtc)
    {
        if (IsArchived) return WorkItemErrors.Archived;
        if (!CanEdit) return WorkItemErrors.InvalidTransition;
        Title = title.Trim();
        Description = Clean(description);
        CategoryId = categoryId;
        Priority = priority;
        StartDate = startDate;
        DueDate = dueDate;
        Touch(nowUtc);
        return Result.Success();
    }

    public Result ChangeConfidentiality(string level, DateTime nowUtc)
    {
        if (IsArchived) return WorkItemErrors.Archived;
        if (!CanEdit) return WorkItemErrors.InvalidTransition;
        Confidentiality = level;
        Touch(nowUtc);
        return Result.Success();
    }

    // ── lifecycle (03-design §5) ──

    public Result Start(DateTime nowUtc) => Move([WorkItemStatuses.Open], WorkItemStatuses.InProgress, null, nowUtc);

    public Result Hold(string reason, DateTime nowUtc) =>
        Move([WorkItemStatuses.Open, WorkItemStatuses.InProgress], WorkItemStatuses.OnHold, reason, nowUtc);

    public Result Resume(DateTime nowUtc) => Move([WorkItemStatuses.OnHold], WorkItemStatuses.InProgress, null, nowUtc);

    public Result Cancel(string reason, DateTime nowUtc) =>
        Move([WorkItemStatuses.Open, WorkItemStatuses.InProgress, WorkItemStatuses.OnHold], WorkItemStatuses.Cancelled, reason, nowUtc);

    public Result Reopen(string reason, DateTime nowUtc)
    {
        var moved = Move([WorkItemStatuses.Closed], WorkItemStatuses.InProgress, reason, nowUtc);
        if (moved.IsSuccess)
        {
            ClosedAtUtc = null;
            ClosedById = null;
            Outcome = null;
            ExceptionReason = null;
        }
        return moved;
    }

    public bool CanClose => !IsArchived && Status is WorkItemStatuses.Open or WorkItemStatuses.InProgress;

    public Result Close(string outcome, string? exceptionReason, Guid closedBy, DateTime nowUtc)
    {
        if (IsArchived) return WorkItemErrors.Archived;
        if (Status is not (WorkItemStatuses.Open or WorkItemStatuses.InProgress or WorkItemStatuses.InReview))
            return WorkItemErrors.InvalidTransition;
        Status = WorkItemStatuses.Closed;
        Outcome = outcome.Trim();
        ExceptionReason = Clean(exceptionReason);
        StatusReason = null;
        ClosedAtUtc = nowUtc;
        ClosedById = closedBy;
        Touch(nowUtc);
        return Result.Success();
    }

    public Result SendForClosureApproval(DateTime nowUtc) =>
        Move([WorkItemStatuses.Open, WorkItemStatuses.InProgress], WorkItemStatuses.InReview, null, nowUtc);

    /// <summary>Closure rejected or withdrawn: back to in progress.</summary>
    public Result BackFromReview(DateTime nowUtc) => Move([WorkItemStatuses.InReview], WorkItemStatuses.InProgress, null, nowUtc);

    private Result Move(string[] from, string to, string? reason, DateTime nowUtc)
    {
        if (IsArchived) return WorkItemErrors.Archived;
        if (!from.Contains(Status)) return WorkItemErrors.InvalidTransition;
        Status = to;
        StatusReason = Clean(reason);
        Touch(nowUtc);
        return Result.Success();
    }

    // ── archive (11) ──

    public Result Archive(string reason, Guid by, DateTime nowUtc)
    {
        if (IsArchived) return WorkItemErrors.Archived;
        if (!WorkItemStatuses.IsFinished(Status)) return WorkItemErrors.ArchiveNotAllowed;
        ArchivedAtUtc = nowUtc;
        ArchivedById = by;
        ArchiveReason = reason.Trim();
        Touch(nowUtc);
        return Result.Success();
    }

    public Result Unarchive(DateTime nowUtc)
    {
        if (!IsArchived) return WorkItemErrors.NotArchived;
        ArchivedAtUtc = null;
        ArchivedById = null;
        ArchiveReason = null;
        Touch(nowUtc);
        return Result.Success();
    }

    public DateOnly? DeleteAvailableFrom(int daysAfterArchive) =>
        ArchivedAtUtc is { } at ? DateOnly.FromDateTime(at.AddDays(daysAfterArchive)) : null;

    private void Touch(DateTime nowUtc) => UpdatedAtUtc = nowUtc;

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>A person on a work item (A4): owner, member, viewer or creator.</summary>
public sealed class WorkItemPerson
{
    public Guid WorkItemId { get; private set; }
    public Guid UserId { get; private set; }
    public string Role { get; private set; } = WorkItemRoles.Member;
    public Guid AddedById { get; private set; }
    public DateTime AddedAtUtc { get; private set; }

    private WorkItemPerson() { }

    public static WorkItemPerson Create(Guid workItemId, Guid userId, string role, Guid addedById, DateTime nowUtc) => new()
    {
        WorkItemId = workItemId, UserId = userId, Role = role, AddedById = addedById, AddedAtUtc = nowUtc,
    };

    internal void SetRole(string role) => Role = role;
}

/// <summary>One line of a work item's history, shown on the item (A5).</summary>
public sealed class WorkItemActivity
{
    public Guid Id { get; private set; }
    public Guid WorkItemId { get; private set; }
    public string Kind { get; private set; } = string.Empty;
    public Guid ActorId { get; private set; }
    public DateTime OccurredAtUtc { get; private set; }
    public string Data { get; private set; } = "{}";

    private WorkItemActivity() { }

    public static WorkItemActivity Create(Guid workItemId, string kind, Guid actorId, string dataJson, DateTime nowUtc) => new()
    {
        Id = Guid.CreateVersion7(), WorkItemId = workItemId, Kind = kind, ActorId = actorId, Data = dataJson, OccurredAtUtc = nowUtc,
    };
}

public sealed class WorkItemUpdate
{
    public Guid Id { get; private set; }
    public Guid WorkItemId { get; private set; }
    public string Kind { get; private set; } = WorkItemUpdateKinds.Update;
    public string Body { get; private set; } = string.Empty;
    public Guid AuthorId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    private WorkItemUpdate() { }

    public static WorkItemUpdate Create(Guid workItemId, string kind, string body, Guid authorId, DateTime nowUtc) => new()
    {
        Id = Guid.CreateVersion7(), WorkItemId = workItemId, Kind = kind, Body = body.Trim(), AuthorId = authorId, CreatedAtUtc = nowUtc,
    };
}

public sealed class WorkItemUpdateRequest
{
    public const string ClosedAnswered = "answered";
    public const string ClosedReassigned = "reassigned";
    public const string ClosedCancelled = "cancelled";

    public Guid Id { get; private set; }
    public Guid WorkItemId { get; private set; }
    public Guid RequestedById { get; private set; }
    public Guid RequestedOfId { get; private set; }
    public string? Message { get; private set; }
    public DateTime RequestedAtUtc { get; private set; }
    public Guid? AnsweredByUpdateId { get; private set; }
    public DateTime? ClosedAtUtc { get; private set; }
    public string? CloseReason { get; private set; }

    private WorkItemUpdateRequest() { }

    public static WorkItemUpdateRequest Create(Guid workItemId, Guid requestedBy, Guid requestedOf, string? message, DateTime nowUtc) => new()
    {
        Id = Guid.CreateVersion7(), WorkItemId = workItemId, RequestedById = requestedBy, RequestedOfId = requestedOf,
        Message = string.IsNullOrWhiteSpace(message) ? null : message.Trim(), RequestedAtUtc = nowUtc,
    };

    public void Close(string reason, Guid? updateId, DateTime nowUtc)
    {
        ClosedAtUtc = nowUtc;
        CloseReason = reason;
        AnsweredByUpdateId = updateId;
    }
}

public sealed class WorkItemComment
{
    public Guid Id { get; private set; }
    public Guid WorkItemId { get; private set; }
    public Guid AuthorId { get; private set; }
    public string? Body { get; private set; }
    public Guid[] MentionedUserIds { get; private set; } = [];
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? EditedAtUtc { get; private set; }
    public DateTime? DeletedAtUtc { get; private set; }

    public bool IsDeleted => DeletedAtUtc is not null;

    private WorkItemComment() { }

    public static WorkItemComment Create(Guid workItemId, Guid authorId, string body, IEnumerable<Guid> mentions, DateTime nowUtc) => new()
    {
        Id = Guid.CreateVersion7(), WorkItemId = workItemId, AuthorId = authorId, Body = body.Trim(),
        MentionedUserIds = [.. mentions.Distinct()], CreatedAtUtc = nowUtc,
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

public sealed class WorkItemClosureRequest
{
    public Guid Id { get; private set; }
    public Guid WorkItemId { get; private set; }
    public Guid RequestedById { get; private set; }
    public Guid ApproverId { get; private set; }
    public string Outcome { get; private set; } = string.Empty;
    public string? ExceptionReason { get; private set; }
    public string Status { get; private set; } = ClosureRequestStatuses.Pending;
    public DateTime RequestedAtUtc { get; private set; }
    public DateTime? DecidedAtUtc { get; private set; }
    public Guid? DecidedById { get; private set; }
    public string? DecisionNote { get; private set; }

    public bool IsPending => Status == ClosureRequestStatuses.Pending;

    private WorkItemClosureRequest() { }

    public static WorkItemClosureRequest Create(Guid workItemId, Guid requestedBy, Guid approverId, string outcome, string? exceptionReason,
        DateTime nowUtc) => new()
    {
        Id = Guid.CreateVersion7(), WorkItemId = workItemId, RequestedById = requestedBy, ApproverId = approverId,
        Outcome = outcome.Trim(), ExceptionReason = string.IsNullOrWhiteSpace(exceptionReason) ? null : exceptionReason.Trim(),
        RequestedAtUtc = nowUtc,
    };

    public void Decide(string status, Guid by, string? note, DateTime nowUtc)
    {
        Status = status;
        DecidedById = by;
        DecisionNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        DecidedAtUtc = nowUtc;
    }
}

/// <summary>Single-row settings (03-design §12, 09 §7, 11 §4).</summary>
public sealed class WorkItemSettings
{
    public const int SingletonId = 1;

    public int Id { get; private set; } = SingletonId;
    public string ClosureApproval { get; private set; } = ClosureApprovalModes.OneStage;
    public int DefaultDueDays { get; private set; } = 30;
    public bool AttachmentsEnabled { get; private set; } = true;
    public int AttachmentMaxFileMb { get; private set; } = 25;
    public int AttachmentMaxFilesPerUpload { get; private set; } = 10;
    public int AttachmentItemQuotaMb { get; private set; } = 500;
    public string[] AttachmentDisabledKinds { get; private set; } = [];
    public int AttachmentKeepRemovedDays { get; private set; } = 30;
    public int DeleteAfterArchiveDays { get; private set; } = 30;
    public DateTime? UpdatedAtUtc { get; private set; }
    public Guid? UpdatedById { get; private set; }

    private WorkItemSettings() { }

    public static WorkItemSettings Default() => new();

    public void Update(string closureApproval, int defaultDueDays, bool attachmentsEnabled,
        int maxFileMb, int maxFilesPerUpload, int itemQuotaMb, IEnumerable<string> disabledKinds, int keepRemovedDays,
        int deleteAfterArchiveDays, Guid by, DateTime nowUtc)
    {
        ClosureApproval = closureApproval;
        DefaultDueDays = defaultDueDays;
        AttachmentsEnabled = attachmentsEnabled;
        AttachmentMaxFileMb = maxFileMb;
        AttachmentMaxFilesPerUpload = maxFilesPerUpload;
        AttachmentItemQuotaMb = itemQuotaMb;
        AttachmentDisabledKinds = [.. disabledKinds.Distinct().Order(StringComparer.Ordinal)];
        AttachmentKeepRemovedDays = keepRemovedDays;
        DeleteAfterArchiveDays = deleteAfterArchiveDays;
        UpdatedById = by;
        UpdatedAtUtc = nowUtc;
    }
}

/// <summary>A file attached to a work item (09). The file itself lives on disk under <see cref="StorageKey"/>.</summary>
public sealed class WorkItemAttachment
{
    public const string ScanClean = "clean";
    public const string ScanPending = "pending";
    public const string ScanSkipped = "skipped";

    public Guid Id { get; private set; }
    public Guid WorkItemId { get; private set; }
    public string OriginalName { get; private set; } = string.Empty;
    public string Extension { get; private set; } = string.Empty;
    public string Kind { get; private set; } = string.Empty;
    public string ContentType { get; private set; } = string.Empty;
    public long SizeBytes { get; private set; }
    public string Sha256 { get; private set; } = string.Empty;
    public string StorageKey { get; private set; } = string.Empty;
    public string? Description { get; private set; }
    public string ScanStatus { get; private set; } = ScanSkipped;
    public string? ScanEngine { get; private set; }
    public DateTime? ScannedAtUtc { get; private set; }
    public Guid UploadedById { get; private set; }
    public DateTime UploadedAtUtc { get; private set; }
    public DateTime? RemovedAtUtc { get; private set; }
    public Guid? RemovedById { get; private set; }
    public string? RemovalReason { get; private set; }
    public DateTime? PurgedAtUtc { get; private set; }

    public bool IsRemoved => RemovedAtUtc is not null;

    private WorkItemAttachment() { }

    public static WorkItemAttachment Create(Guid id, Guid workItemId, string name, string extension, string kind, string contentType,
        long size, string sha256, string storageKey, string? description, string scanStatus, string? scanEngine, Guid uploadedBy,
        DateTime nowUtc) => new()
    {
        Id = id, WorkItemId = workItemId, OriginalName = name, Extension = extension, Kind = kind, ContentType = contentType,
        SizeBytes = size, Sha256 = sha256, StorageKey = storageKey,
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
        ScanStatus = scanStatus, ScanEngine = scanEngine, ScannedAtUtc = scanStatus == ScanClean ? nowUtc : null,
        UploadedById = uploadedBy, UploadedAtUtc = nowUtc,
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

    public void MarkScanned(string engine, DateTime nowUtc)
    {
        ScanStatus = ScanClean;
        ScanEngine = engine;
        ScannedAtUtc = nowUtc;
    }

    public void MarkPurged(DateTime nowUtc) => PurgedAtUtc = nowUtc;
}

/// <summary>Tombstone of a permanently deleted record (11 §4), shared by every module that deletes.</summary>
public sealed class DeletedRecord
{
    public Guid Id { get; private set; }
    public string RecordKind { get; private set; } = string.Empty;
    public Guid RecordId { get; private set; }
    public string Reference { get; private set; } = string.Empty;
    public string? Title { get; private set; }
    public string Confidentiality { get; private set; } = Constants.Confidentiality.Internal;
    public string? CategoryCode { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public Guid? CreatedById { get; private set; }
    public DateTime ArchivedAtUtc { get; private set; }
    public Guid ArchivedById { get; private set; }
    public string ArchiveReason { get; private set; } = string.Empty;
    public DateTime DeletedAtUtc { get; private set; }
    public Guid DeletedById { get; private set; }
    public string DeleteReason { get; private set; } = string.Empty;
    public string Summary { get; private set; } = "{}";
    public DateTime? FilesPurgedAtUtc { get; private set; }

    /// <summary>Feature 08 Q8: whether the record's KPI history was kept or removed with it, and how many facts went.</summary>
    public string? KpiHistory { get; private set; }
    public int? KpiFactsRemoved { get; private set; }

    private DeletedRecord() { }

    public void RecordKpiChoice(string choice, int removed)
    {
        KpiHistory = choice;
        KpiFactsRemoved = choice == KpiHistoryChoices.Remove ? removed : null;
    }

    public static DeletedRecord ForWorkItem(WorkItem item, string? categoryCode, string summaryJson, Guid deletedBy, string reason,
        DateTime nowUtc, bool hasFiles) => new()
    {
        Id = Guid.CreateVersion7(),
        RecordKind = "work_item",
        RecordId = item.Id,
        Reference = item.Reference,
        Title = item.Confidentiality == Constants.Confidentiality.Internal ? item.Title : null,
        Confidentiality = item.Confidentiality,
        CategoryCode = categoryCode,
        CreatedAtUtc = item.CreatedAtUtc,
        CreatedById = item.CreatedById,
        ArchivedAtUtc = item.ArchivedAtUtc ?? nowUtc,
        ArchivedById = item.ArchivedById ?? deletedBy,
        ArchiveReason = item.ArchiveReason ?? string.Empty,
        DeletedAtUtc = nowUtc,
        DeletedById = deletedBy,
        DeleteReason = reason.Trim(),
        Summary = summaryJson,
        FilesPurgedAtUtc = hasFiles ? null : nowUtc,
    };

    /// <summary>Tombstone of a standalone task (feature 06, 03-design §17). Standalone tasks are always internal.</summary>
    public static DeletedRecord ForTask(WorkTask task, string? typeCode, string summaryJson, Guid deletedBy, string reason,
        DateTime nowUtc, bool hasFiles) => new()
    {
        Id = Guid.CreateVersion7(),
        RecordKind = "task",
        RecordId = task.Id,
        Reference = task.Reference,
        Title = task.Title,
        Confidentiality = Constants.Confidentiality.Internal,
        CategoryCode = typeCode,
        CreatedAtUtc = task.CreatedAtUtc,
        CreatedById = task.CreatedById,
        ArchivedAtUtc = task.ArchivedAtUtc ?? nowUtc,
        ArchivedById = task.ArchivedById ?? deletedBy,
        ArchiveReason = task.ArchiveReason ?? string.Empty,
        DeletedAtUtc = nowUtc,
        DeletedById = deletedBy,
        DeleteReason = reason.Trim(),
        Summary = summaryJson,
        FilesPurgedAtUtc = hasFiles ? null : nowUtc,
    };

    /// <summary>Tombstone of a report (feature 09, 03-design §20). The title is kept only for internal reports.</summary>
    public static DeletedRecord ForReport(Report report, string? typeCode, string summaryJson, Guid deletedBy, string reason,
        DateTime nowUtc, bool hasFiles) => new()
    {
        Id = Guid.CreateVersion7(),
        RecordKind = "report",
        RecordId = report.Id,
        Reference = report.Reference,
        Title = report.EffectiveLevel == Constants.Confidentiality.Internal ? report.Title : report.Reference,
        Confidentiality = report.EffectiveLevel,
        CategoryCode = typeCode,
        CreatedAtUtc = report.CreatedAtUtc,
        CreatedById = report.CreatedById,
        ArchivedAtUtc = report.ArchivedAtUtc ?? nowUtc,
        ArchivedById = report.ArchivedById ?? deletedBy,
        ArchiveReason = report.ArchiveReason ?? string.Empty,
        DeletedAtUtc = nowUtc,
        DeletedById = deletedBy,
        DeleteReason = reason.Trim(),
        Summary = summaryJson,
        FilesPurgedAtUtc = hasFiles ? null : nowUtc,
    };

    /// <summary>
    /// Tombstone of a document (feature 11, 03-design §9). The title is kept only when the document was internal, record included. One that
    /// goes with its record and was never archived itself takes the record's archive date, person and reason (RV1).
    /// </summary>
    public static DeletedRecord ForDocument(Document document, string level, string? categoryCode, string summaryJson, Guid deletedBy, string reason,
        DateTime nowUtc, (DateTime AtUtc, Guid ById, string Reason)? recordArchive) => new()
    {
        Id = Guid.CreateVersion7(),
        RecordKind = "document",
        RecordId = document.Id,
        Reference = document.Reference,
        Title = level == Constants.Confidentiality.Internal ? document.Title : null,
        Confidentiality = level,
        CategoryCode = categoryCode,
        CreatedAtUtc = document.CreatedAtUtc,
        CreatedById = document.CreatedById,
        ArchivedAtUtc = document.ArchivedAtUtc ?? recordArchive?.AtUtc ?? nowUtc,
        ArchivedById = document.ArchivedById ?? recordArchive?.ById ?? deletedBy,
        ArchiveReason = document.ArchiveReason ?? recordArchive?.Reason ?? string.Empty,
        DeletedAtUtc = nowUtc,
        DeletedById = deletedBy,
        DeleteReason = reason.Trim(),
        Summary = summaryJson,
        FilesPurgedAtUtc = null,   // a document always has a version, and so a file
    };

    public void MarkFilesPurged(DateTime nowUtc) => FilesPurgedAtUtc = nowUtc;
}
