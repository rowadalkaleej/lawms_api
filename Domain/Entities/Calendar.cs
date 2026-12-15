using Domain.Services;
using Domain.Errors;

namespace Domain.Entities;

/// <summary>
/// A meeting, follow-up or legal date on the calendar (feature 06, 03-design §12.2). Repeats are expanded on read (A12).
/// A legal date needs a source note and a second person who verifies it (§12.3); changing its date or time resets that.
/// </summary>
public sealed class CalendarEvent
{
    private readonly List<CalendarEventPerson> _people = [];

    public Guid Id { get; private set; }
    public Guid? WorkItemId { get; private set; }
    public string Type { get; private set; } = CalendarEventTypes.Meeting;
    public string Title { get; private set; } = string.Empty;
    public DateOnly EventDate { get; private set; }
    public TimeOnly? StartTime { get; private set; }
    public TimeOnly? EndTime { get; private set; }
    public string? LocationNote { get; private set; }
    public string? SourceNote { get; private set; }
    public string? Frequency { get; private set; }
    public short? DayValue { get; private set; }
    public DateOnly? RepeatUntil { get; private set; }
    public string Status { get; private set; } = CalendarEventStatuses.Scheduled;
    public string? CancelReason { get; private set; }
    public DateTime? CancelledAtUtc { get; private set; }
    public string? Verification { get; private set; }
    public Guid? VerifierId { get; private set; }
    public DateTime? VerifiedAtUtc { get; private set; }
    public string? VerificationNote { get; private set; }
    public Guid CreatedById { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }

    public uint Version { get; private set; }

    public IReadOnlyList<CalendarEventPerson> People => _people;

    public bool IsLegalDate => Type == CalendarEventTypes.LegalDate;
    public bool IsCancelled => Status == CalendarEventStatuses.Cancelled;
    public bool IsRecurring => Frequency is not null;

    private CalendarEvent() { }

    public static CalendarEvent Create(string type, string title, DateOnly date, TimeOnly? start, TimeOnly? end, Guid? workItemId,
        string? locationNote, string? sourceNote, Guid? verifierId, string? frequency, int? day, DateOnly? repeatUntil,
        IReadOnlyCollection<Guid> invitees, Guid createdById, DateTime nowUtc)
    {
        var e = new CalendarEvent
        {
            Id = Guid.CreateVersion7(),
            WorkItemId = workItemId,
            Type = type,
            Title = title.Trim(),
            EventDate = date,
            StartTime = start,
            EndTime = start is null ? null : end,
            LocationNote = Clean(locationNote),
            SourceNote = type == CalendarEventTypes.LegalDate ? Clean(sourceNote) : null,
            VerifierId = type == CalendarEventTypes.LegalDate ? verifierId : null,
            Verification = type == CalendarEventTypes.LegalDate ? LegalDateVerification.NotVerified : null,
            Frequency = frequency,
            DayValue = frequency is null ? null : (short?)day,
            RepeatUntil = frequency is null ? null : repeatUntil,
            CreatedById = createdById,
            CreatedAtUtc = nowUtc,
        };
        foreach (var u in invitees.Distinct())
            e._people.Add(CalendarEventPerson.Create(e.Id, u, nowUtc));
        return e;
    }

    /// <summary>Changes the event; returns true when a verified legal date went back to "not verified" (§12.3).</summary>
    public Result<bool> Update(string title, DateOnly date, TimeOnly? start, TimeOnly? end, string? locationNote, string? sourceNote,
        Guid? verifierId, string? frequency, int? day, DateOnly? repeatUntil, DateTime nowUtc)
    {
        if (IsCancelled) return CalendarErrors.Cancelled;
        var whenChanged = date != EventDate || start != StartTime || (start is null ? null : end) != EndTime
                          || frequency != Frequency || (frequency is null ? null : (short?)day) != DayValue;
        var verifierChanged = IsLegalDate && verifierId != VerifierId;
        Title = title.Trim();
        EventDate = date;
        StartTime = start;
        EndTime = start is null ? null : end;
        LocationNote = Clean(locationNote);
        Frequency = frequency;
        DayValue = frequency is null ? null : (short?)day;
        RepeatUntil = frequency is null ? null : repeatUntil;
        var reset = false;
        if (IsLegalDate)
        {
            SourceNote = Clean(sourceNote);
            VerifierId = verifierId;
            if ((whenChanged || verifierChanged) && Verification == LegalDateVerification.Verified)
            {
                Verification = LegalDateVerification.NotVerified;
                VerifiedAtUtc = null;
                reset = true;
            }
        }
        UpdatedAtUtc = nowUtc;
        return reset;
    }

    public (IReadOnlyList<Guid> Added, IReadOnlyList<Guid> Removed) SetInvitees(IReadOnlyCollection<Guid> userIds, DateTime nowUtc)
    {
        var wanted = userIds.ToHashSet();
        var removed = _people.Where(p => !wanted.Contains(p.UserId)).Select(p => p.UserId).ToList();
        _people.RemoveAll(p => !wanted.Contains(p.UserId));
        var added = wanted.Where(u => _people.All(p => p.UserId != u)).ToList();
        foreach (var u in added)
            _people.Add(CalendarEventPerson.Create(Id, u, nowUtc));
        return (added, removed);
    }

    public bool IsInvited(Guid userId) => _people.Any(p => p.UserId == userId);

    public Result Cancel(string reason, DateTime nowUtc)
    {
        if (IsCancelled) return CalendarErrors.Cancelled;
        Status = CalendarEventStatuses.Cancelled;
        CancelReason = reason.Trim();
        CancelledAtUtc = nowUtc;
        UpdatedAtUtc = nowUtc;
        return Result.Success();
    }

    /// <summary>The verifier's decision on a legal date (§12.3). Reject keeps it not verified, with the note.</summary>
    public Result Verify(bool verified, string? note, Guid by, DateTime nowUtc)
    {
        if (!IsLegalDate) return CalendarErrors.NotLegalDate;
        if (IsCancelled) return CalendarErrors.Cancelled;
        if (VerifierId != by) return CalendarErrors.NotVerifier;
        if (Verification == LegalDateVerification.Verified) return CalendarErrors.AlreadyVerified;
        if (verified)
        {
            Verification = LegalDateVerification.Verified;
            VerifiedAtUtc = nowUtc;
            VerificationNote = null;
        }
        else
        {
            VerificationNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        }
        UpdatedAtUtc = nowUtc;
        return Result.Success();
    }

    /// <summary>The dates this event falls on in <c>[from, to)</c>.</summary>
    public IEnumerable<DateOnly> OccurrencesIn(DateOnly from, DateOnly to) =>
        Frequency is null
            ? EventDate >= from && EventDate < to ? [EventDate] : []
            : Recurrence.Occurrences(Frequency, DayValue ?? 0, EventDate, RepeatUntil, from, to);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

public sealed class CalendarEventPerson
{
    public Guid EventId { get; private set; }
    public Guid UserId { get; private set; }
    public DateTime AddedAtUtc { get; private set; }

    private CalendarEventPerson() { }

    public static CalendarEventPerson Create(Guid eventId, Guid userId, DateTime nowUtc) => new()
    {
        EventId = eventId, UserId = userId, AddedAtUtc = nowUtc,
    };
}
