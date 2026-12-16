using Domain.Errors;

namespace Domain.Entities;

/// <summary>What one routing is made of (03-design §10). The service has already checked people, access and rules.</summary>
public sealed record RoutingDraft(
    Guid SendId, string SubjectKind, Guid SubjectId, Guid? WorkItemId, string Purpose, Guid FromUserId, Guid ToUserId,
    string? Instructions, string Priority, DateOnly? DueDate, bool RequiresAck, Guid? ParentId, short ChainDepth, Guid? ResentFromId);

/// <summary>
/// A routing (feature 07): one record sent by one person to one recipient for a purpose (02-architecture A1). The life
/// cycle is <c>received → in_action → completed | returned | cancelled</c> (03-design §5). State changes return
/// <see cref="Result"/>; the routing service adds activity, notifications, pending actions and audit around them.
/// </summary>
public sealed class Routing
{
    public Guid Id { get; private set; }
    public string Reference { get; private set; } = string.Empty;
    public int ReferenceYear { get; private set; }
    public int ReferenceNumber { get; private set; }
    public Guid SendId { get; private set; }
    public string SubjectKind { get; private set; } = RoutingSubjectKinds.WorkItem;
    public Guid SubjectId { get; private set; }
    public Guid? WorkItemId { get; private set; }
    public string Purpose { get; private set; } = RoutingPurposes.Action;
    public Guid FromUserId { get; private set; }
    public Guid ToUserId { get; private set; }
    public Guid? ParentId { get; private set; }
    public Guid? ResentFromId { get; private set; }
    public short ChainDepth { get; private set; }
    public string? Instructions { get; private set; }
    public string Priority { get; private set; } = Priorities.Medium;
    public DateOnly? DueDate { get; private set; }
    public bool RequiresAck { get; private set; }
    public string Status { get; private set; } = RoutingStatuses.Received;
    public string? Response { get; private set; }
    public string? ReturnReason { get; private set; }
    public string? CancelReason { get; private set; }
    public string? CancelCause { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? AcknowledgedAtUtc { get; private set; }
    public DateTime? StartedAtUtc { get; private set; }
    public DateTime? FinishedAtUtc { get; private set; }
    public Guid? FinishedById { get; private set; }
    public DateOnly? OverdueNotifiedFor { get; private set; }

    /// <summary>PostgreSQL <c>xmin</c>: optimistic concurrency.</summary>
    public uint Version { get; private set; }

    public bool IsOpen => RoutingStatuses.IsOpen(Status);
    public bool IsAcknowledged => AcknowledgedAtUtc is not null;

    private Routing() { }

    public static Routing Create(int year, int number, RoutingDraft d, DateTime nowUtc) => new()
    {
        Id = Guid.CreateVersion7(),
        ReferenceYear = year,
        ReferenceNumber = number,
        Reference = FormatReference(year, number),
        SendId = d.SendId,
        SubjectKind = d.SubjectKind,
        SubjectId = d.SubjectId,
        WorkItemId = d.WorkItemId,
        Purpose = d.Purpose,
        FromUserId = d.FromUserId,
        ToUserId = d.ToUserId,
        ParentId = d.ParentId,
        ChainDepth = d.ChainDepth,
        ResentFromId = d.ResentFromId,
        Instructions = string.IsNullOrWhiteSpace(d.Instructions) ? null : d.Instructions.Trim(),
        Priority = d.Priority,
        DueDate = RoutingPurposes.Get(d.Purpose).AllowsDue ? d.DueDate : null,
        RequiresAck = RoutingPurposes.Get(d.Purpose).AckFixed || d.RequiresAck,
        Status = RoutingStatuses.Received,
        CreatedAtUtc = nowUtc,
    };

    public static string FormatReference(int year, int number) =>
        $"RT-{year}-{number.ToString("00000", System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>Overdue = open with a deadline before today.</summary>
    public bool IsOverdue(DateOnly today) => IsOpen && DueDate is { } due && due < today;

    // ── recipient actions (03-design §5) ──

    /// <summary>Acknowledge receipt. A transfer routing is completed by its acknowledgment (Q19).</summary>
    public Result Acknowledge(DateTime nowUtc)
    {
        if (!IsOpen || !RequiresAck || IsAcknowledged) return RoutingErrors.InvalidTransition;
        AcknowledgedAtUtc = nowUtc;
        if (Purpose == RoutingPurposes.Transfer)
            Finish(RoutingStatuses.Completed, ToUserId, nowUtc);
        return Result.Success();
    }

    public Result Start(DateTime nowUtc)
    {
        if (Status != RoutingStatuses.Received || Purpose is RoutingPurposes.Information or RoutingPurposes.Transfer)
            return RoutingErrors.InvalidTransition;
        AcknowledgedAtUtc ??= nowUtc;
        StartedAtUtc = nowUtc;
        Status = RoutingStatuses.InAction;
        return Result.Success();
    }

    public Result Complete(string? response, DateTime nowUtc)
    {
        if (!IsOpen || Purpose is RoutingPurposes.Information or RoutingPurposes.Transfer) return RoutingErrors.InvalidTransition;
        var text = string.IsNullOrWhiteSpace(response) ? null : response.Trim();
        if (Purpose == RoutingPurposes.Response && (text is null || text.Length < RoutingLimits.ResponseMin))
            return RoutingErrors.ResponseRequired;
        if (text is { Length: > RoutingLimits.ResponseMax }) return RoutingErrors.ResponseRequired;
        Response = text;
        AcknowledgedAtUtc ??= nowUtc;
        Finish(RoutingStatuses.Completed, ToUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Information is done when read (Q18).</summary>
    public Result MarkRead(DateTime nowUtc)
    {
        if (Status != RoutingStatuses.Received || Purpose != RoutingPurposes.Information) return RoutingErrors.InvalidTransition;
        AcknowledgedAtUtc ??= nowUtc;
        Finish(RoutingStatuses.Completed, ToUserId, nowUtc);
        return Result.Success();
    }

    public Result Return(string reason, DateTime nowUtc)
    {
        if (!IsOpen || Purpose == RoutingPurposes.Transfer) return RoutingErrors.InvalidTransition;
        var text = reason?.Trim() ?? "";
        if (text.Length is < RoutingLimits.ReasonMin or > RoutingLimits.ReasonMax) return RoutingErrors.ReasonRequired;
        ReturnReason = text;
        AcknowledgedAtUtc ??= nowUtc;
        Finish(RoutingStatuses.Returned, ToUserId, nowUtc);
        return Result.Success();
    }

    // ── sender and record ──

    /// <summary>
    /// Cancel by the sender (<paramref name="by"/> set) or by a record hook (cause other than sender, <paramref name="by"/> may be null).
    /// Transfers can't be cancelled by the sender (R27); hooks may end any open routing.
    /// </summary>
    public Result Cancel(string cause, string? reason, Guid? by, DateTime nowUtc)
    {
        if (!IsOpen || !RoutingCancelCauses.IsValid(cause)) return RoutingErrors.InvalidTransition;
        if (cause == RoutingCancelCauses.Sender && Purpose == RoutingPurposes.Transfer) return RoutingErrors.InvalidTransition;
        var text = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (text is { Length: > RoutingLimits.ReasonMax }) text = text[..RoutingLimits.ReasonMax];
        CancelCause = cause;
        CancelReason = text;
        Finish(RoutingStatuses.Cancelled, by, nowUtc);
        return Result.Success();
    }

    /// <summary>The overdue job tells the recipient once per deadline (03-design §11).</summary>
    public bool MarkOverdueNotified()
    {
        if (DueDate is not { } due || OverdueNotifiedFor == due) return false;
        OverdueNotifiedFor = due;
        return true;
    }

    private void Finish(string status, Guid? by, DateTime nowUtc)
    {
        Status = status;
        FinishedAtUtc = nowUtc;
        FinishedById = by;
    }
}

/// <summary>One press of "Send": the group of routings created together (the Sent tab rows, 05-api §2).</summary>
public sealed class RoutingSend
{
    public Guid Id { get; private set; }
    public string SubjectKind { get; private set; } = RoutingSubjectKinds.WorkItem;
    public Guid SubjectId { get; private set; }
    public Guid? WorkItemId { get; private set; }
    public string Purpose { get; private set; } = RoutingPurposes.Action;
    public Guid FromUserId { get; private set; }
    public short RecipientCount { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    private RoutingSend() { }

    public static RoutingSend Create(string subjectKind, Guid subjectId, Guid? workItemId, string purpose, Guid from, int recipients, DateTime nowUtc) => new()
    {
        Id = Guid.CreateVersion7(),
        SubjectKind = subjectKind,
        SubjectId = subjectId,
        WorkItemId = workItemId,
        Purpose = purpose,
        FromUserId = from,
        RecipientCount = (short)recipients,
        CreatedAtUtc = nowUtc,
    };
}

/// <summary>The single inbox settings row (03-design §16).</summary>
public sealed class RoutingSettings
{
    public const int SingletonId = 1;

    public int Id { get; private set; } = SingletonId;
    public short DefaultResponseWorkingDays { get; private set; }
    public short MaxRecipients { get; private set; } = 20;
    public bool AllowForward { get; private set; } = true;
    public short CompletedTabDays { get; private set; } = 90;
    public Guid? UpdatedById { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }

    public static RoutingSettings Default() => new();

    public static bool InRange(int defaultDays, int maxRecipients, int completedDays) =>
        defaultDays is >= 0 and <= 30 && maxRecipients is >= 1 and <= RoutingLimits.AbsoluteMaxRecipients && completedDays is >= 7 and <= 365;

    public void Update(int defaultDays, int maxRecipients, bool allowForward, int completedDays, Guid by, DateTime nowUtc)
    {
        DefaultResponseWorkingDays = (short)defaultDays;
        MaxRecipients = (short)maxRecipients;
        AllowForward = allowForward;
        CompletedTabDays = (short)completedDays;
        UpdatedById = by;
        UpdatedAtUtc = nowUtc;
    }
}
