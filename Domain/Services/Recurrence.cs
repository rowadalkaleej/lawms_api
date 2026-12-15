namespace Domain.Services;

/// <summary>
/// Pure repeat arithmetic (03-design §10, §12.2). Weekly: day of week 0–6 (Sunday = 0). Monthly: day of month 1–31;
/// in a shorter month the last day is used, and the next month goes back to the chosen day (31 Jan → 28 Feb → 31 Mar).
/// </summary>
public static class Recurrence
{
    /// <summary>The first date strictly after <paramref name="after"/> that matches the rule.</summary>
    public static DateOnly Next(string frequency, int day, DateOnly after)
    {
        switch (frequency)
        {
            case RecurrenceFrequencies.Weekly:
            {
                var diff = ((day - (int)after.DayOfWeek) + 7) % 7;
                return after.AddDays(diff == 0 ? 7 : diff);
            }
            case RecurrenceFrequencies.Monthly:
            {
                var sameMonth = InMonth(after.Year, after.Month, day);
                if (sameMonth > after)
                    return sameMonth;
                var next = new DateOnly(after.Year, after.Month, 1).AddMonths(1);
                return InMonth(next.Year, next.Month, day);
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(frequency), frequency, "Unknown repeat rule.");
        }
    }

    /// <summary>The first date on or after <paramref name="from"/> that matches the rule.</summary>
    public static DateOnly OnOrAfter(string frequency, int day, DateOnly from) => Next(frequency, day, from.AddDays(-1));

    /// <summary>
    /// Occurrences of a repeating event in <c>[from, to)</c>: the event's own date first, then each matching date
    /// after it, up to <paramref name="until"/> (inclusive) when set.
    /// </summary>
    public static IEnumerable<DateOnly> Occurrences(string frequency, int day, DateOnly first, DateOnly? until, DateOnly from, DateOnly to)
    {
        var current = first;
        if (current < from)
        {
            // jump close to the window without walking every occurrence since the first date
            current = OnOrAfter(frequency, day, from);
            if (current <= first) current = first;
        }
        var guard = 0;
        while (current < to && (until is null || current <= until) && guard++ < 400)
        {
            if (current >= from)
                yield return current;
            current = Next(frequency, day, current);
        }
    }

    private static DateOnly InMonth(int year, int month, int day) =>
        new(year, month, Math.Min(day, DateTime.DaysInMonth(year, month)));
}
