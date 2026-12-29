using Domain.Entities;

namespace Domain.Services;

/// <summary>
/// Working-time arithmetic (feature 04, 09 §3.1): weekdays on / off with their own hours, non-working dates and a
/// time zone. Pure; all inputs and outputs are UTC.
/// </summary>
public sealed class WorkingTimeCalendar
{
    public const int MinutesPerDay = 24 * 60;
    private const int MaxDaysScanned = 3700;   // ~10 years; validation guarantees at least one working day

    private readonly TimeZoneInfo _zone;
    private readonly WorkingDay[] _week;
    private readonly HashSet<DateOnly> _closed;

    public WorkingTimeCalendar(string timeZone, IReadOnlyList<WorkingDay> week, IEnumerable<DateOnly> nonWorkingDates)
    {
        _zone = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
        _week = new WorkingDay[7];
        for (var d = 0; d < 7; d++)
            _week[d] = week.FirstOrDefault(w => w.Day == d) ?? new WorkingDay(d, false, TimeOnly.MinValue, TimeOnly.MinValue);
        _closed = [.. nonWorkingDates];
        if (!Enumerable.Range(0, 7).Any(d => IsWorkingWeekday(d)))
            throw new ArgumentException("The working time needs at least one working day.", nameof(week));
    }

    public static WorkingTimeCalendar Default { get; } = new(WorkingTime.DefaultTimeZone, WorkingTime.DefaultWeek, []);

    public TimeZoneInfo Zone => _zone;

    /// <summary>Average length of a working day in minutes (feature 08: working minutes shown as working days).</summary>
    public int AverageWorkingDayMinutes =>
        (int)Math.Round(_week.Where(w => w.On && w.End > w.Start).Average(w => (w.End - w.Start).TotalMinutes));

    public DateOnly LocalDate(DateTime utc) => DateOnly.FromDateTime(ToLocal(utc));

    /// <summary>Midnight that starts a local day.</summary>
    public DateTime StartOfDayUtc(DateOnly date) => ToUtc(date.ToDateTime(TimeOnly.MinValue));

    public bool IsWorkingDate(DateOnly date) => IsWorkingWeekday((int)date.DayOfWeek) && !_closed.Contains(date);

    public bool IsOpen(DateTime utc)
    {
        var local = ToLocal(utc);
        var date = DateOnly.FromDateTime(local);
        if (!IsWorkingDate(date))
            return false;
        var (start, end) = Hours(date);
        return local >= start && local < end;
    }

    /// <summary>The time itself when open, otherwise the next opening time.</summary>
    public DateTime NextOpen(DateTime utc) => ToUtc(NormalizeLocal(ToLocal(utc)));

    /// <summary>Adds working time: whole days as working days (same position in the day), the rest as working minutes.</summary>
    public DateTime AddWorking(DateTime startUtc, int minutes)
    {
        var local = NormalizeLocal(ToLocal(startUtc));
        var days = minutes / MinutesPerDay;
        var rest = minutes % MinutesPerDay;
        if (days > 0)
            local = AddWorkingDays(local, days);
        if (rest > 0)
            local = AddWorkingMinutes(local, rest);
        return ToUtc(local);
    }

    /// <summary>Plain clock time (policies with timing "any time").</summary>
    public static DateTime AddClock(DateTime startUtc, int minutes) => startUtc.AddMinutes(minutes);

    /// <summary>Working minutes between two instants (for "waiting n working hours" in lists).</summary>
    public int WorkingMinutesBetween(DateTime fromUtc, DateTime toUtc)
    {
        if (toUtc <= fromUtc)
            return 0;
        var from = ToLocal(fromUtc);
        var to = ToLocal(toUtc);
        var total = 0.0;
        var date = DateOnly.FromDateTime(from);
        var last = DateOnly.FromDateTime(to);
        for (var i = 0; date <= last && i < MaxDaysScanned; i++, date = date.AddDays(1))
        {
            if (!IsWorkingDate(date))
                continue;
            var (start, end) = Hours(date);
            var a = from > start ? from : start;
            var b = to < end ? to : end;
            if (b > a)
                total += (b - a).TotalMinutes;
        }
        return (int)total;
    }

    private bool IsWorkingWeekday(int day) => _week[day] is { On: true } w && w.End > w.Start;

    private (DateTime Start, DateTime End) Hours(DateOnly date)
    {
        var w = _week[(int)date.DayOfWeek];
        return (date.ToDateTime(w.Start), date.ToDateTime(w.End));
    }

    private DateTime NormalizeLocal(DateTime local)
    {
        var date = DateOnly.FromDateTime(local);
        for (var i = 0; i < MaxDaysScanned; i++, date = date.AddDays(1))
        {
            if (!IsWorkingDate(date))
                continue;
            var (start, end) = Hours(date);
            if (local < start)
                return start;
            if (local < end)
                return local;
        }
        throw new InvalidOperationException("No working time found in the next ten years.");
    }

    private DateTime AddWorkingDays(DateTime local, int days)
    {
        var date = DateOnly.FromDateTime(local);
        var offset = local - Hours(date).Start;
        for (var i = 0; days > 0 && i < MaxDaysScanned; i++)
        {
            date = date.AddDays(1);
            if (IsWorkingDate(date))
                days--;
        }
        var (start, end) = Hours(date);
        var at = start + offset;
        return at < end ? at : end;
    }

    private DateTime AddWorkingMinutes(DateTime local, int minutes)
    {
        var remaining = (double)minutes;
        for (var i = 0; i < MaxDaysScanned; i++)
        {
            local = NormalizeLocal(local);
            var end = Hours(DateOnly.FromDateTime(local)).End;
            var available = (end - local).TotalMinutes;
            if (remaining <= available)
                return local.AddMinutes(remaining);
            remaining -= available;
            local = end;
        }
        throw new InvalidOperationException("No working time found in the next ten years.");
    }

    private DateTime ToLocal(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), _zone);

    private DateTime ToUtc(DateTime local)
    {
        var unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        // Riyadh has no DST; for other zones an invalid local time moves forward by the gap.
        while (_zone.IsInvalidTime(unspecified))
            unspecified = unspecified.AddMinutes(30);
        return TimeZoneInfo.ConvertTimeToUtc(unspecified, _zone);
    }
}
