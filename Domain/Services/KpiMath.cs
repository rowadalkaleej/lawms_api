using Domain.Entities;

namespace Domain.Services;

/// <summary>A rate with its base (03-design §6): <c>Value</c> null ⇒ N/A (no eligible records, K2).</summary>
public sealed record RateValue(int? Value, int Base, bool FewRecords);

/// <summary>Pure KPI math (02-architecture A6): rates with the N/A rule, medians, load level, period bounds.</summary>
public static class KpiMath
{
    public static RateValue Rate(int numerator, int denominator, int minRecords) =>
        denominator <= 0
            ? new RateValue(null, 0, false)
            : new RateValue((int)Math.Round(numerator * 100m / denominator, MidpointRounding.AwayFromZero), denominator, denominator < minRecords);

    public static double? Median(IReadOnlyCollection<double> values)
    {
        if (values.Count == 0) return null;
        var sorted = values.OrderBy(v => v).ToArray();
        var mid = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }

    public static double? Average(IReadOnlyCollection<double> values) => values.Count == 0 ? null : values.Average();

    /// <summary>Load points of the open tasks (03-design §7): to do, in progress, in review weighted by complexity.</summary>
    public static int LoadPoints(KpiSettings s, int simple, int moderate, int complex) =>
        simple * s.WeightSimple + moderate * s.WeightModerate + complex * s.WeightComplex;

    /// <summary>Percent of capacity (rounded); capacity 0 ⇒ any load is high (int.MaxValue), none is light.</summary>
    public static int LoadPercent(int points, int capacity) =>
        capacity <= 0 ? (points > 0 ? int.MaxValue : 0) : (int)Math.Round(points * 100m / capacity, MidpointRounding.AwayFromZero);

    public static string LoadLevel(KpiSettings s, int percent) =>
        percent < s.LightBelowPercent ? LoadLevels.Light : percent <= s.HighAbovePercent ? LoadLevels.Moderate : LoadLevels.High;

    /// <summary>On time (K6): done on or before the due date in force; no due date ⇒ null. Approved excuse ⇒ on time (X11).</summary>
    public static bool? OnTime(DateOnly? due, DateOnly finishedOn, bool excused = false) =>
        due is null ? null : excused || finishedOn <= due.Value;

    /// <summary>Period bounds for a preset relative to <paramref name="today"/> (app time zone, Q16).</summary>
    public static (DateOnly From, DateOnly To) Bounds(string preset, DateOnly today) => preset switch
    {
        KpiPeriods.Last30 => (today.AddDays(-29), today),
        KpiPeriods.Last180 => (today.AddDays(-179), today),
        KpiPeriods.ThisMonth => (new DateOnly(today.Year, today.Month, 1), today),
        KpiPeriods.LastMonth => (new DateOnly(today.Year, today.Month, 1).AddMonths(-1), new DateOnly(today.Year, today.Month, 1).AddDays(-1)),
        KpiPeriods.ThisYear => (new DateOnly(today.Year, 1, 1), today),
        _ => (today.AddDays(-89), today),
    };

    /// <summary>Resolves preset or custom range; null when invalid (3-design §13 Kpi.PeriodInvalid).</summary>
    public static (DateOnly From, DateOnly To, string Preset)? Resolve(string? preset, DateOnly? from, DateOnly? to, string defaultPreset, DateOnly today)
    {
        if (from is not null || to is not null)
        {
            if (from is null || to is null || from > to || from < KpiPeriods.Earliest || to.Value.DayNumber - from.Value.DayNumber + 1 > KpiPeriods.MaxDays)
                return null;
            return (from.Value, to.Value, KpiPeriods.Custom);
        }
        var p = string.IsNullOrWhiteSpace(preset) ? defaultPreset : preset;
        if (!KpiPeriods.IsPreset(p)) return null;
        var (f, t) = Bounds(p, today);
        return (f, t, p);
    }

    /// <summary>Colour band of a rate against the settings (good / warn / low) or a target (X3).</summary>
    public static string Tone(decimal value, KpiSettings s, KpiTarget? target, string direction)
    {
        if (target is not null)
        {
            var meets = target.Direction == KpiDirections.Lower ? value <= target.Target : value >= target.Target;
            if (meets) return "good";
            var close = target.Direction == KpiDirections.Lower ? value <= target.Target + target.WarnMargin : value >= target.Target - target.WarnMargin;
            return close ? "warn" : "low";
        }
        if (direction != KpiDirections.Higher) return "neutral";
        return value >= s.GoodRatePercent ? "good" : value >= s.WarnRatePercent ? "warn" : "low";
    }
}
