using Domain.Entities;

namespace Domain.Services;

/// <summary>What the reminder job must send for one open action now (09 §5).</summary>
public readonly record struct ReminderStep(bool Remind, short EscalateToLevel)
{
    public static ReminderStep Nothing => new(false, 0);
    public bool Escalate => EscalateToLevel > 0;
    public bool Any => Remind || Escalate;
}

/// <summary>
/// Decides reminder and escalation steps from a priority policy, the working-time calendar and the action's state
/// (09 §2 AR2–AR9, §3). Pure and unit-tested.
/// </summary>
public static class ActionReminderSchedule
{
    public static ReminderStep Next(
        PendingAction action, ActionReminderPolicy policy, WorkingTimeCalendar calendar, DateTime nowUtc, bool assigneeActive = true)
    {
        if (!action.IsOpen || !policy.IsEnabled)
            return ReminderStep.Nothing;

        var anyTime = policy.Timing == ReminderTimings.AnyTime;
        if (!anyTime && !calendar.IsOpen(nowUtc))
            return ReminderStep.Nothing;   // AR5a: working-time policies send only while open

        DateTime Add(DateTime from, int minutes) =>
            anyTime ? WorkingTimeCalendar.AddClock(from, minutes) : calendar.AddWorking(from, minutes);

        var start = action.ClockStartUtc;

        // Reminder to the assignee.
        var remind = false;
        if (assigneeActive)
        {
            if (action.ReminderCount == 0)
            {
                var dueTodayOrLate = action.DueDate is { } due && due <= calendar.LocalDate(nowUtc);   // AR8
                remind = dueTodayOrLate || nowUtc >= Add(start, policy.FirstAfterMinutes);
            }
            else if (action.LastRemindedAtUtc is { } last)
            {
                remind = nowUtc >= Add(last, policy.RepeatEveryMinutes);
            }
        }

        // Escalation (AR6, AR9).
        short escalateTo = 0;
        if (policy.EscalateAfterMinutes is { } after)
        {
            short target = !assigneeActive ? (short)1 : (short)0;
            if (nowUtc >= Add(start, after))
                target = 1;
            if (nowUtc >= Add(start, after * 2))
                target = 2;

            if (target > action.EscalationLevel)
                escalateTo = target;
            else if (action.EscalationLevel > 0 && action.LastEscalatedAtUtc is { } lastEsc
                     && nowUtc >= Add(lastEsc, WorkingTimeCalendar.MinutesPerDay))
                escalateTo = action.EscalationLevel;   // daily repeat at the current level
        }

        return new ReminderStep(remind, escalateTo);
    }
}
