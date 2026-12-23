using Domain.Constants;
using Domain.Errors;

namespace Domain.Entities;

/// <summary>What a new letter is made of. The service has already checked people, dates, links and permissions.</summary>
public sealed record LetterDraft(
    string Type, string Direction, string Subject, string Party, string? PartyReference, DateOnly LetterDate, string? Summary,
    Guid ResponsibleId, Guid? WorkItemId, Guid? TaskId, Guid? ReplyToId, DateOnly? ReplyDueDate);

/// <summary>
/// A letter in the correspondence register (feature 10, table <c>correspondence</c>). One entity for incoming, outgoing and
/// internal letters; the direction decides the states (A1, A2). A letter is at least restricted and only the people
/// assigned to it see it (Q9, 09 §1). State changes return <see cref="Result"/>; services add activity,
/// notifications, pending actions and audit around them.
/// </summary>
public sealed class Letter
{
    public Guid Id { get; private set; }
    public string Reference { get; private set; } = string.Empty;
    public int ReferenceYear { get; private set; }
    public int ReferenceNumber { get; private set; }
    public string Type { get; private set; } = CorrespondenceTypes.Incoming;
    public string Direction { get; private set; } = CorrespondenceDirections.Received;
    public string Status { get; private set; } = CorrespondenceStatuses.Registered;
    public string Subject { get; private set; } = string.Empty;
    public string Party { get; private set; } = string.Empty;
    public string? PartyReference { get; private set; }
    public DateOnly LetterDate { get; private set; }
    public string? Summary { get; private set; }
    public Guid ResponsibleId { get; private set; }
    public Guid? WorkItemId { get; private set; }
    public Guid? TaskId { get; private set; }
    public Guid? ReplyToId { get; private set; }
    public bool ReplyRequired { get; private set; }
    public DateOnly? ReplyDueDate { get; private set; }
    public DateTime? AnsweredAtUtc { get; private set; }
    public Guid? ApproverId { get; private set; }
    public Guid? SubmittedById { get; private set; }
    public DateTime? SubmittedAtUtc { get; private set; }
    public DateTime? ApprovedAtUtc { get; private set; }
    public DateOnly? SentOn { get; private set; }
    public string? StatusReason { get; private set; }
    public DateTime? ClosedAtUtc { get; private set; }
    public Guid CreatedById { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }
    public DateTime? ArchivedAtUtc { get; private set; }
    public Guid? ArchivedById { get; private set; }
    public string? ArchiveReason { get; private set; }

    /// <summary>PostgreSQL <c>xmin</c>: optimistic concurrency.</summary>
    public uint Version { get; private set; }

    public bool IsArchived => ArchivedAtUtc is not null;
    public bool IsReceived => Direction == CorrespondenceDirections.Received;
    public bool IsOpen => CorrespondenceStatuses.IsOpen(Status);

    /// <summary>"Needs our reply": required, not answered yet, still being handled.</summary>
    public bool AwaitsReply => ReplyRequired && AnsweredAtUtc is null && CorrespondenceStatuses.IsAwaitingReply(Status);

    private Letter() { }

    public static Letter Create(int year, int number, LetterDraft d, Guid by, DateTime nowUtc) => new()
    {
        Id = Guid.CreateVersion7(), ReferenceYear = year, ReferenceNumber = number, Reference = FormatReference(year, number),
        Type = d.Type, Direction = d.Direction,
        Status = d.Direction == CorrespondenceDirections.Received ? CorrespondenceStatuses.Registered : CorrespondenceStatuses.Draft,
        Subject = d.Subject.Trim(), Party = d.Party.Trim(), PartyReference = Clean(d.PartyReference), LetterDate = d.LetterDate,
        Summary = Clean(d.Summary), ResponsibleId = d.ResponsibleId, WorkItemId = d.WorkItemId, TaskId = d.TaskId, ReplyToId = d.ReplyToId,
        ReplyRequired = d.ReplyDueDate is not null, ReplyDueDate = d.ReplyDueDate, CreatedById = by, CreatedAtUtc = nowUtc,
    };

    public static string FormatReference(int year, int number) =>
        $"COR-{year}-{number.ToString("0000", System.Globalization.CultureInfo.InvariantCulture)}";

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    // ── details ──

    public Result UpdateDetails(string subject, string party, string? partyReference, DateOnly letterDate, string? summary, DateTime nowUtc)
    {
        var ok = Require(Status is CorrespondenceStatuses.Registered or CorrespondenceStatuses.InProgress or CorrespondenceStatuses.Draft);
        if (ok.IsFailure) return ok;
        Subject = subject.Trim();
        Party = party.Trim();
        PartyReference = Clean(partyReference);
        LetterDate = letterDate;
        Summary = Clean(summary);
        Touch(nowUtc);
        return Result.Success();
    }

    /// <summary>
    /// Null = no reply needed. The service asks for a reason when a date that was set changes (CR14). A new date on a reopened
    /// letter that was already answered means another reply is needed, so it waits for one again.
    /// </summary>
    public Result SetReplyDeadline(DateOnly? dueDate, DateTime nowUtc)
    {
        var ok = Require(CorrespondenceStatuses.IsAwaitingReply(Status));
        if (ok.IsFailure) return ok;
        ReplyRequired = dueDate is not null;
        ReplyDueDate = dueDate;
        if (dueDate is not null) AnsweredAtUtc = null;
        Touch(nowUtc);
        return Result.Success();
    }

    public Result ChangeResponsible(Guid userId, DateTime nowUtc)
    {
        var ok = Require(IsOpen);
        if (ok.IsFailure) return ok;
        if (userId == ResponsibleId) return CorrespondenceErrors.SameResponsible;
        if (Status == CorrespondenceStatuses.InApproval && userId == ApproverId) return CorrespondenceErrors.ResponsibleIsApprover;   // AP6
        ResponsibleId = userId;
        Touch(nowUtc);
        return Result.Success();
    }

    /// <summary>CR17: once. The service links the whole reply thread, so the state of each letter does not matter here.</summary>
    public Result Link(Guid workItemId, Guid? taskId, DateTime nowUtc)
    {
        if (WorkItemId is not null) return CorrespondenceErrors.AlreadyLinked;
        WorkItemId = workItemId;
        TaskId = taskId ?? TaskId;
        Touch(nowUtc);
        return Result.Success();
    }

    // ── received letters ──

    public Result Start(DateTime nowUtc) => Move(Status == CorrespondenceStatuses.Registered, CorrespondenceStatuses.InProgress, null, nowUtc);

    /// <summary>The final answer went out (Q12). Only while the letter is being handled; false when nothing changed.</summary>
    public bool MarkAnswered(DateTime nowUtc)
    {
        if (IsArchived || !CorrespondenceStatuses.IsAwaitingReply(Status)) return false;
        Status = CorrespondenceStatuses.Responded;
        AnsweredAtUtc = nowUtc;
        Touch(nowUtc);
        return true;
    }

    public Result Close(string? reason, DateTime nowUtc)
    {
        var ok = Require(CorrespondenceStatuses.IsAwaitingReply(Status) || Status == CorrespondenceStatuses.Responded);
        if (ok.IsFailure) return ok;
        if (AwaitsReply && string.IsNullOrWhiteSpace(reason)) return CorrespondenceErrors.ReasonRequired;   // CR6
        ClosedAtUtc = nowUtc;
        return Move(true, CorrespondenceStatuses.Closed, reason, nowUtc);
    }

    /// <summary>D2: always with a new reply date, or null when no reply is needed any more.</summary>
    public Result Reopen(string reason, DateOnly? replyDue, DateTime nowUtc)
    {
        var ok = Move(Status == CorrespondenceStatuses.Closed, CorrespondenceStatuses.InProgress, reason, nowUtc);
        if (ok.IsFailure) return ok;
        ClosedAtUtc = null;
        return SetReplyDeadline(replyDue, nowUtc);
    }

    /// <summary>09 §5: the responsible person has left the company. Works in every state, so no letter gets stuck.</summary>
    public Result HandOver(Guid userId, DateTime nowUtc)
    {
        if (userId == ResponsibleId) return CorrespondenceErrors.SameResponsible;
        if (Status == CorrespondenceStatuses.InApproval && userId == ApproverId) return CorrespondenceErrors.ResponsibleIsApprover;
        ResponsibleId = userId;
        Touch(nowUtc);
        return Result.Success();
    }

    // ── letters we send ──

    public Result Submit(Guid approverId, Guid by, DateTime nowUtc)
    {
        var ok = Require(Status == CorrespondenceStatuses.Draft);
        if (ok.IsFailure) return ok;
        if (approverId == CreatedById || approverId == ResponsibleId || approverId == by) return CorrespondenceErrors.SelfDecision;   // CR10
        ApproverId = approverId;
        SubmittedById = by;
        SubmittedAtUtc = nowUtc;
        return Move(true, CorrespondenceStatuses.InApproval, null, nowUtc);
    }

    /// <summary>The department manager submits: approved in the same step, with no request and no second person (feature 11, 09 §4).</summary>
    public Result ApproveByDefault(Guid by, DateTime nowUtc)
    {
        var ok = Move(Status == CorrespondenceStatuses.Draft, CorrespondenceStatuses.Approved, null, nowUtc);
        if (ok.IsFailure) return ok;
        ApproverId = by;
        SubmittedById = by;
        SubmittedAtUtc = nowUtc;
        ApprovedAtUtc = nowUtc;
        return ok;
    }

    /// <summary>Approved while waiting. <paramref name="by"/> is the chosen approver, or the department manager.</summary>
    public Result Approve(Guid by, DateTime nowUtc)
    {
        var ok = Move(Status == CorrespondenceStatuses.InApproval, CorrespondenceStatuses.Approved, null, nowUtc);
        if (ok.IsFailure) return ok;
        ApproverId = by;
        ApprovedAtUtc = nowUtc;
        return ok;
    }

    /// <summary>Back to draft: returned by the approver, recalled, or taken back after approval (AP4, CR11).</summary>
    public Result BackToDraft(DateTime nowUtc)
    {
        var ok = Move(Status is CorrespondenceStatuses.InApproval or CorrespondenceStatuses.Approved, CorrespondenceStatuses.Draft, null, nowUtc);
        if (ok.IsFailure) return ok;
        ApproverId = null;
        SubmittedById = null;
        SubmittedAtUtc = null;
        ApprovedAtUtc = null;
        return ok;
    }

    public Result MarkSent(DateOnly sentOn, DateTime nowUtc)
    {
        if (IsArchived) return CorrespondenceErrors.Archived;
        if (Status is CorrespondenceStatuses.Draft or CorrespondenceStatuses.InApproval) return CorrespondenceErrors.ApprovalRequired;   // CR9
        var ok = Move(Status == CorrespondenceStatuses.Approved, CorrespondenceStatuses.Sent, null, nowUtc);
        if (ok.IsSuccess) SentOn = sentOn;
        return ok;
    }

    // ── both ──

    public Result Cancel(string reason, DateTime nowUtc) => Move(IsOpen, CorrespondenceStatuses.Cancelled, reason, nowUtc);

    public Result Archive(Guid by, string reason, DateTime nowUtc)
    {
        if (IsArchived) return CorrespondenceErrors.Archived;
        if (!CorrespondenceStatuses.IsArchivable(Status)) return CorrespondenceErrors.ArchiveNotAllowed;
        ArchivedAtUtc = nowUtc;
        ArchivedById = by;
        ArchiveReason = reason.Trim();
        Touch(nowUtc);
        return Result.Success();
    }

    public Result Unarchive(DateTime nowUtc)
    {
        if (!IsArchived) return CorrespondenceErrors.InvalidState;
        ArchivedAtUtc = null;
        ArchivedById = null;
        ArchiveReason = null;
        Touch(nowUtc);
        return Result.Success();
    }

    private Result Require(bool allowed) =>
        IsArchived ? CorrespondenceErrors.Archived : allowed ? Result.Success() : CorrespondenceErrors.InvalidState;

    private Result Move(bool allowed, string to, string? reason, DateTime nowUtc)
    {
        var ok = Require(allowed);
        if (ok.IsFailure) return ok;
        Status = to;
        StatusReason = Clean(reason);
        Touch(nowUtc);
        return Result.Success();
    }

    private void Touch(DateTime nowUtc) => UpdatedAtUtc = nowUtc;
}

public sealed class LetterActivity
{
    public Guid Id { get; private set; }
    public Guid LetterId { get; private set; }
    public string Kind { get; private set; } = string.Empty;
    public Guid? ActorId { get; private set; }
    public DateTime OccurredAtUtc { get; private set; }
    public string Data { get; private set; } = "{}";

    private LetterActivity() { }

    public static LetterActivity Create(Guid letterId, string kind, Guid? actorId, string data, DateTime nowUtc) => new()
    {
        Id = Guid.CreateVersion7(), LetterId = letterId, Kind = kind, ActorId = actorId, Data = data, OccurredAtUtc = nowUtc,
    };
}

/// <summary>A due-soon / overdue notice already sent for one reply date, so two servers never send it twice.</summary>
public sealed class LetterDeadlineNotice
{
    public const string DueSoon = "due_soon";
    public const string Overdue = "overdue";

    public Guid LetterId { get; private set; }
    public string Step { get; private set; } = DueSoon;
    public DateOnly DueDate { get; private set; }
    public DateTime SentAtUtc { get; private set; }

    private LetterDeadlineNotice() { }

    public static LetterDeadlineNotice Create(Guid letterId, string step, DateOnly dueDate, DateTime nowUtc) => new()
    {
        LetterId = letterId, Step = step, DueDate = dueDate, SentAtUtc = nowUtc,
    };
}

/// <summary>A file on a letter. Same columns as <see cref="TaskAttachment"/>.</summary>
public sealed class LetterAttachment
{
    public Guid Id { get; private set; }
    public Guid LetterId { get; private set; }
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

    private LetterAttachment() { }

    public static LetterAttachment Create(Guid id, Guid letterId, string originalName, string extension, string kind, string contentType, long size,
        string sha256, string storageKey, string? description, string scanStatus, string? scanEngine, Guid uploadedById, DateTime nowUtc) => new()
    {
        Id = id, LetterId = letterId, OriginalName = originalName, Extension = extension, Kind = kind, ContentType = contentType,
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
