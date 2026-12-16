using AwesomeAssertions;
using Domain.Constants;
using Domain.Entities;
using Domain.Errors;
using Domain.Services;

namespace LAWMS.UnitTests.Domain;

/// <summary>Feature 08 phase 1 gate: KPI math truth tables (03-design §6, §7), evaluation, excuse, time entry and settings rules.</summary>
public sealed class KpiDomainTests
{
    private static readonly DateTime Now = new(2026, 12, 16, 8, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2026, 12, 16);

    [Theory]
    [InlineData(0, 0, 5, null, 0, false)]          // no eligible records ⇒ N/A (K2)
    [InlineData(0, 3, 5, 0, 3, true)]              // few records
    [InlineData(4, 5, 5, 80, 5, false)]
    [InlineData(2, 3, 5, 67, 3, true)]             // rounding half away from zero
    [InlineData(1, 8, 5, 13, 8, false)]
    public void Rate_follows_the_N_A_and_few_records_rules(int num, int den, int min, int? value, int @base, bool few)
    {
        var r = KpiMath.Rate(num, den, min);
        r.Value.Should().Be(value);
        r.Base.Should().Be(@base);
        r.FewRecords.Should().Be(few);
    }

    [Fact]
    public void Median_handles_empty_odd_and_even_sets()
    {
        KpiMath.Median([]).Should().BeNull();
        KpiMath.Median([5, 1, 3]).Should().Be(3);
        KpiMath.Median([4, 1, 3, 2]).Should().Be(2.5);
    }

    [Theory]
    [InlineData(0, 0, 0, 0, LoadLevels.Light)]
    [InlineData(5, 2, 0, 9, LoadLevels.Light)]          // 9/20 = 45 %
    [InlineData(0, 6, 0, 12, LoadLevels.Moderate)]      // 60 % is moderate
    [InlineData(0, 4, 4, 20, LoadLevels.Moderate)]      // 100 % still moderate
    [InlineData(0, 0, 7, 21, LoadLevels.High)]          // 105 %
    public void Load_points_and_level_use_weights_and_capacity(int simple, int moderate, int complex, int points, string level)
    {
        var s = KpiSettings.Default();
        var p = KpiMath.LoadPoints(s, simple, moderate, complex);
        p.Should().Be(points);
        KpiMath.LoadLevel(s, KpiMath.LoadPercent(p, s.CapacityPoints)).Should().Be(level);
    }

    [Fact]
    public void Zero_capacity_makes_any_load_high()
    {
        var s = KpiSettings.Default();
        KpiMath.LoadLevel(s, KpiMath.LoadPercent(1, 0)).Should().Be(LoadLevels.High);
        KpiMath.LoadLevel(s, KpiMath.LoadPercent(0, 0)).Should().Be(LoadLevels.Light);
    }

    [Fact]
    public void On_time_compares_with_the_due_date_and_counts_excused_delays()
    {
        KpiMath.OnTime(null, Today).Should().BeNull();
        KpiMath.OnTime(Today, Today).Should().BeTrue();
        KpiMath.OnTime(Today.AddDays(-1), Today).Should().BeFalse();
        KpiMath.OnTime(Today.AddDays(-1), Today, excused: true).Should().BeTrue();
    }

    [Theory]
    [InlineData(KpiPeriods.Last30, "2026-11-17", "2026-12-16")]
    [InlineData(KpiPeriods.Last90, "2026-09-18", "2026-12-16")]
    [InlineData(KpiPeriods.ThisMonth, "2026-12-01", "2026-12-16")]
    [InlineData(KpiPeriods.LastMonth, "2026-11-01", "2026-11-30")]
    [InlineData(KpiPeriods.ThisYear, "2026-01-01", "2026-12-16")]
    public void Period_presets_resolve_in_the_app_calendar(string preset, string from, string to)
    {
        var r = KpiMath.Resolve(preset, null, null, KpiPeriods.Last90, Today);
        r.Should().NotBeNull();
        r!.Value.From.Should().Be(DateOnly.Parse(from));
        r.Value.To.Should().Be(DateOnly.Parse(to));
    }

    [Fact]
    public void Custom_periods_are_checked()
    {
        KpiMath.Resolve(null, new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31), KpiPeriods.Last90, Today)!.Value.Preset.Should().Be(KpiPeriods.Custom);
        KpiMath.Resolve(null, new DateOnly(2025, 1, 1), new DateOnly(2026, 12, 31), KpiPeriods.Last90, Today).Should().BeNull();   // > 366 days
        KpiMath.Resolve(null, Today, Today.AddDays(-1), KpiPeriods.Last90, Today).Should().BeNull();
        KpiMath.Resolve(null, new DateOnly(2019, 6, 1), new DateOnly(2019, 7, 1), KpiPeriods.Last90, Today).Should().BeNull();
        KpiMath.Resolve(null, Today, null, KpiPeriods.Last90, Today).Should().BeNull();
        KpiMath.Resolve("weird", null, null, KpiPeriods.Last90, Today).Should().BeNull();
        KpiMath.Resolve(null, null, null, KpiPeriods.Last30, Today)!.Value.Preset.Should().Be(KpiPeriods.Last30);
    }

    [Fact]
    public void Tone_uses_settings_or_a_target()
    {
        var s = KpiSettings.Default();
        KpiMath.Tone(90, s, null, KpiDirections.Higher).Should().Be("good");
        KpiMath.Tone(75, s, null, KpiDirections.Higher).Should().Be("warn");
        KpiMath.Tone(50, s, null, KpiDirections.Higher).Should().Be("low");
        KpiMath.Tone(50, s, null, KpiDirections.Lower).Should().Be("neutral");
        var target = KpiTarget.Create(KpiCatalog.OnTimeRate, 95, KpiDirections.Higher, 5, Guid.NewGuid(), Now);
        KpiMath.Tone(90, s, target, KpiDirections.Higher).Should().Be("warn");
        KpiMath.Tone(89, s, target, KpiDirections.Higher).Should().Be("low");
        var lower = KpiTarget.Create(KpiCatalog.ReviewTurnaround, 8, KpiDirections.Lower, 4, Guid.NewGuid(), Now);
        KpiMath.Tone(6, s, lower, KpiDirections.Lower).Should().Be("good");
        KpiMath.Tone(11, s, lower, KpiDirections.Lower).Should().Be("warn");
        KpiMath.Tone(13, s, lower, KpiDirections.Lower).Should().Be("low");
    }

    [Fact]
    public void Evaluation_rules_E1_to_E4()
    {
        var assignee = Guid.NewGuid();
        var evaluator = Guid.NewGuid();
        var e = TaskEvaluation.Start(Guid.NewGuid(), assignee, Now);
        var scores = new EvaluationScores(4, 5, 4, 5, 4);
        e.Evaluate(assignee, scores, null, Now).Error.Should().Be(KpiErrors.EvaluationNotAllowed);
        e.Evaluate(evaluator, scores with { Accuracy = 6 }, null, Now).Error.Should().Be(KpiErrors.ScoresInvalid);
        e.Evaluate(evaluator, scores, "  good  ", Now).IsSuccess.Should().BeTrue();
        e.Average.Should().Be(4.4m);
        e.Note.Should().Be("good");
        e.Evaluate(Guid.NewGuid(), scores, null, Now).Error.Should().Be(KpiErrors.EvaluationExists);
        e.Evaluate(evaluator, scores with { Accuracy = 1 }, null, Now.AddHours(1)).IsSuccess.Should().BeTrue();
        e.EvaluationUpdatedAtUtc.Should().Be(Now.AddHours(1));
        e.ClearEvaluation();
        e.HasEvaluation.Should().BeFalse();
        e.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void Self_assessment_once_by_the_assignee()
    {
        var assignee = Guid.NewGuid();
        var e = TaskEvaluation.Start(Guid.NewGuid(), assignee, Now);
        var scores = new EvaluationScores(3, 3, 3, 3, 3);
        e.AssessSelf(Guid.NewGuid(), scores, null, Now).Error.Should().Be(KpiErrors.Forbidden);
        e.AssessSelf(assignee, scores, null, Now).IsSuccess.Should().BeTrue();
        e.SelfAverage.Should().Be(3m);
        e.AssessSelf(assignee, scores, null, Now).Error.Should().Be(KpiErrors.SelfAssessmentExists);
    }

    [Fact]
    public void Delay_excuse_is_decided_once_and_never_by_the_requester()
    {
        var requester = Guid.NewGuid();
        var x = TaskDelayExcuse.Request(Guid.NewGuid(), DelayExcuseReasons.ExternalParty, " court postponed ", requester, Now);
        x.Reason.Should().Be("court postponed");
        x.Decide(true, requester, null, Now).Error.Should().Be(KpiErrors.ExcuseSelf);
        x.Decide(false, Guid.NewGuid(), "no proof", Now).IsSuccess.Should().BeTrue();
        x.Decide(true, Guid.NewGuid(), null, Now).Error.Should().Be(KpiErrors.ExcuseDecided);
        x.Renew(DelayExcuseReasons.Other, "new proof", requester, Now);
        x.IsPending.Should().BeTrue();
        x.Decide(true, Guid.NewGuid(), null, Now).IsSuccess.Should().BeTrue();
        x.IsApproved.Should().BeTrue();
    }

    [Fact]
    public void Timer_stops_between_one_minute_and_one_day()
    {
        var t = TaskTimeEntry.StartTimer(Guid.NewGuid(), Guid.NewGuid(), Today, Now);
        t.IsRunning.Should().BeTrue();
        t.Stop(Now.AddSeconds(10));
        t.Minutes.Should().Be(1);
        var long1 = TaskTimeEntry.StartTimer(Guid.NewGuid(), Guid.NewGuid(), Today, Now);
        long1.Stop(Now.AddDays(3));
        long1.Minutes.Should().Be(KpiLimits.MinutesPerEntryMax);
    }

    [Fact]
    public void Settings_validation_checks_ranges_and_order()
    {
        var ok = KpiSettings.Default().Values;
        KpiSettings.Validate(ok).IsSuccess.Should().BeTrue();
        KpiSettings.Validate(ok with { LightBelowPercent = 100, HighAbovePercent = 100 }).IsFailure.Should().BeTrue();
        KpiSettings.Validate(ok with { WarnRatePercent = 90 }).IsFailure.Should().BeTrue();
        KpiSettings.Validate(ok with { CapacityPoints = 0 }).IsFailure.Should().BeTrue();
        KpiSettings.Validate(ok with { DefaultPeriod = KpiPeriods.Custom }).IsFailure.Should().BeTrue();
    }

    [Fact]
    public void Catalog_codes_are_unique_and_report_kpis_are_reserved()
    {
        KpiCatalog.All.Select(k => k.Code).Should().OnlyHaveUniqueItems();
        KpiCatalog.All.Where(k => !k.Available).Select(k => k.Group).Should().OnlyContain(g => g == "reports");
        KpiFactKinds.Single.Should().BeSubsetOf(KpiFactKinds.All);
    }
}
