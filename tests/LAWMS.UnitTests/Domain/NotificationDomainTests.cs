using AwesomeAssertions;
using Domain.Constants;
using Domain.Entities;
using Domain.Enums;
using Domain.Services;

namespace LAWMS.UnitTests.Domain;

/// <summary>Feature 04 phase 1 gate: catalog sanity and the preference rule (03-design §3, §4).</summary>
public sealed class NotificationCatalogTests
{
    [Fact]
    public void Keys_are_unique_and_every_category_exists()
    {
        NotificationCatalog.All.Select(t => t.Key).Should().OnlyHaveUniqueItems();
        NotificationCatalog.All.Select(t => t.Category).Distinct()
            .Should().BeSubsetOf(NotificationCategories.All.Select(c => c.Key));
    }

    [Fact]
    public void Defaults_and_mandatory_channels_are_supported_channels()
    {
        foreach (var t in NotificationCatalog.All)
        {
            (t.DefaultOn & ~t.Channels).Should().Be(NotificationChannel.None, t.Key);
            (t.Mandatory & ~t.Channels).Should().Be(NotificationChannel.None, t.Key);
            (t.Mandatory & ~t.DefaultOn).Should().Be(NotificationChannel.None, $"{t.Key}: a mandatory channel is on by default");
            t.NameEn.Should().NotBeNullOrWhiteSpace();
            t.NameAr.Should().NotBeNullOrWhiteSpace();
        }
    }

    [Fact]
    public void Security_and_action_required_emails_are_mandatory()
    {
        foreach (var key in new[]
                 {
                     NotificationTypes.PasswordChanged, NotificationTypes.PasswordResetByAdmin, NotificationTypes.SuspiciousSession,
                     NotificationTypes.AccountLocked, NotificationTypes.ActionReminder, NotificationTypes.ActionEscalation,
                 })
            NotificationCatalog.Get(key).IsMandatory(NotificationChannel.Email).Should().BeTrue(key);

        NotificationCatalog.Get(NotificationTypes.AccountLocked).Channels.Should().Be(NotificationChannel.Email);
        NotificationCatalog.Get(NotificationTypes.ActionReminder).Mandatory
            .Should().Be(NotificationChannel.InApp | NotificationChannel.Email);
    }
}

public sealed class PreferenceResolverTests
{
    private static readonly NotificationTypeDefinition Roles = NotificationCatalog.Get(NotificationTypes.RolesChanged);          // in-app on, email off
    private static readonly NotificationTypeDefinition Password = NotificationCatalog.Get(NotificationTypes.PasswordChanged);    // email mandatory
    private static readonly NotificationTypeDefinition Locked = NotificationCatalog.Get(NotificationTypes.AccountLocked);        // email only

    [Fact]
    public void Unsupported_channel_is_off()
    {
        var d = PreferenceResolver.Resolve(Locked, NotificationChannel.InApp, null, true, false);
        d.Should().Be(new ChannelDecision(false, PreferenceReason.NotSupported));
        d.Editable.Should().BeFalse();
    }

    [Fact]
    public void Mandatory_beats_a_lock_a_pause_and_the_users_choice()
    {
        var d = PreferenceResolver.Resolve(Password, NotificationChannel.Email, new OrganisationSetting(false, true), false, true);
        d.Should().Be(new ChannelDecision(true, PreferenceReason.Mandatory));
        d.Editable.Should().BeFalse();
    }

    [Fact]
    public void Admin_lock_beats_the_users_choice()
    {
        PreferenceResolver.Resolve(Roles, NotificationChannel.InApp, new OrganisationSetting(false, true), true, false)
            .Should().Be(new ChannelDecision(false, PreferenceReason.Locked));
    }

    [Fact]
    public void Email_pause_turns_off_email_only()
    {
        PreferenceResolver.Resolve(Roles, NotificationChannel.Email, null, true, true)
            .Should().Be(new ChannelDecision(false, PreferenceReason.EmailPaused));
        PreferenceResolver.Resolve(Roles, NotificationChannel.InApp, null, true, true)
            .Should().Be(new ChannelDecision(true, PreferenceReason.Mine));
    }

    [Fact]
    public void Users_choice_then_organisation_default_then_catalog_default()
    {
        PreferenceResolver.Resolve(Roles, NotificationChannel.Email, new OrganisationSetting(false, false), true, false)
            .Should().Be(new ChannelDecision(true, PreferenceReason.Mine));
        PreferenceResolver.Resolve(Roles, NotificationChannel.Email, new OrganisationSetting(true, false), null, false)
            .Should().Be(new ChannelDecision(true, PreferenceReason.OrganisationDefault));
        PreferenceResolver.Resolve(Roles, NotificationChannel.Email, null, null, false)
            .Should().Be(new ChannelDecision(false, PreferenceReason.CatalogDefault));
        PreferenceResolver.DefaultFor(Roles, NotificationChannel.InApp, null).Should().BeTrue();
        PreferenceResolver.DefaultFor(Roles, NotificationChannel.InApp, new OrganisationSetting(false, false)).Should().BeFalse();
    }
}

/// <summary>Default week: Sunday–Thursday 08:00–16:00, Asia/Riyadh (UTC+3). 2026-12-15 is a Tuesday.</summary>
public sealed class WorkingTimeCalendarTests
{
    private static DateTime Local(int day, int hour, int minute = 0) => new DateTime(2026, 12, day, hour, minute, 0, DateTimeKind.Utc).AddHours(-3);

    [Fact]
    public void Open_only_inside_working_hours_of_working_days()
    {
        var c = WorkingTimeCalendar.Default;
        c.IsOpen(Local(15, 10)).Should().BeTrue();
        c.IsOpen(Local(15, 7, 59)).Should().BeFalse();
        c.IsOpen(Local(15, 16)).Should().BeFalse();
        c.IsOpen(Local(18, 10)).Should().BeFalse();   // Friday
        c.IsOpen(Local(19, 10)).Should().BeFalse();   // Saturday
    }

    [Fact]
    public void Next_open_skips_the_weekend()
    {
        WorkingTimeCalendar.Default.NextOpen(Local(17, 17)).Should().Be(Local(20, 8));
        WorkingTimeCalendar.Default.NextOpen(Local(15, 10)).Should().Be(Local(15, 10));
    }

    [Fact]
    public void Working_minutes_carry_over_closed_time()
    {
        var c = WorkingTimeCalendar.Default;
        c.AddWorking(Local(17, 15), 120).Should().Be(Local(20, 9));                    // 1 h Thursday + 1 h Sunday
        c.AddWorking(Local(15, 10), WorkingTimeCalendar.MinutesPerDay).Should().Be(Local(16, 10));   // one working day
        c.AddWorking(Local(17, 10), WorkingTimeCalendar.MinutesPerDay).Should().Be(Local(20, 10));
        c.WorkingMinutesBetween(Local(17, 15), Local(20, 9)).Should().Be(120);
    }

    [Fact]
    public void Non_working_dates_and_a_changed_week_are_respected()
    {
        var closedWednesday = new WorkingTimeCalendar(WorkingTime.DefaultTimeZone, WorkingTime.DefaultWeek, [new DateOnly(2026, 12, 16)]);
        closedWednesday.IsWorkingDate(new DateOnly(2026, 12, 16)).Should().BeFalse();
        closedWednesday.AddWorking(Local(15, 10), WorkingTimeCalendar.MinutesPerDay).Should().Be(Local(17, 10));

        var week = WorkingTime.DefaultWeek.Select(d => d.Day == 5 ? d with { On = true, Start = new TimeOnly(9, 0), End = new TimeOnly(12, 0) } : d).ToList();
        var withFriday = new WorkingTimeCalendar(WorkingTime.DefaultTimeZone, week, []);
        withFriday.IsOpen(Local(18, 10)).Should().BeTrue();
        withFriday.IsOpen(Local(18, 12)).Should().BeFalse();
    }
}

/// <summary>09-action-required §5: reminders, escalations, working time vs any time.</summary>
public sealed class ActionReminderScheduleTests
{
    private static DateTime Local(int day, int hour, int minute = 0) => new DateTime(2026, 12, day, hour, minute, 0, DateTimeKind.Utc).AddHours(-3);
    private static readonly WorkingTimeCalendar Calendar = WorkingTimeCalendar.Default;

    private static PendingAction Open(string priority, DateTime at, DateOnly? due = null) =>
        PendingAction.Open("task", Guid.NewGuid().ToString(), "T-1", "Task", "مهمة", "/tasks/1",
            Guid.NewGuid(), null, priority, due, at);

    [Fact]
    public void Urgent_first_reminder_after_two_working_hours()
    {
        var action = Open(Priorities.Urgent, Local(15, 10));
        var policy = ActionReminderPolicy.Default(Priorities.Urgent);
        ActionReminderSchedule.Next(action, policy, Calendar, Local(15, 11, 59)).Any.Should().BeFalse();
        ActionReminderSchedule.Next(action, policy, Calendar, Local(15, 12)).Should().Be(new ReminderStep(true, 0));
    }

    [Fact]
    public void Working_time_policy_waits_while_closed_and_any_time_policy_does_not()
    {
        var action = Open(Priorities.Urgent, Local(17, 15));
        var working = ActionReminderPolicy.Default(Priorities.Urgent);
        ActionReminderSchedule.Next(action, working, Calendar, Local(18, 10)).Any.Should().BeFalse();    // Friday: closed
        ActionReminderSchedule.Next(action, working, Calendar, Local(20, 9)).Remind.Should().BeTrue();   // 1 h Thu + 1 h Sun

        var anyTime = ActionReminderPolicy.Create(Priorities.Urgent, true, ReminderTimings.AnyTime, 120, 240, null, [], [], true,
            Guid.NewGuid(), Local(17, 15));
        ActionReminderSchedule.Next(action, anyTime, Calendar, Local(17, 17)).Remind.Should().BeTrue();
    }

    [Fact]
    public void Repeat_after_the_policy_interval()
    {
        var action = Open(Priorities.Urgent, Local(15, 8));
        var policy = ActionReminderPolicy.Default(Priorities.Urgent);
        action.RecordReminder(Local(15, 10));
        ActionReminderSchedule.Next(action, policy, Calendar, Local(15, 13, 59)).Remind.Should().BeFalse();
        ActionReminderSchedule.Next(action, policy, Calendar, Local(15, 14)).Remind.Should().BeTrue();
    }

    [Fact]
    public void Escalates_to_level_one_then_two_then_repeats_daily()
    {
        var action = Open(Priorities.Urgent, Local(14, 10));
        var policy = ActionReminderPolicy.Default(Priorities.Urgent);   // escalate after 1 working day
        ActionReminderSchedule.Next(action, policy, Calendar, Local(15, 10)).EscalateToLevel.Should().Be(1);
        action.RecordEscalation(1, Local(15, 10));
        ActionReminderSchedule.Next(action, policy, Calendar, Local(15, 12)).EscalateToLevel.Should().Be(0);
        ActionReminderSchedule.Next(action, policy, Calendar, Local(16, 10)).EscalateToLevel.Should().Be(2);
        action.RecordEscalation(2, Local(16, 10));
        ActionReminderSchedule.Next(action, policy, Calendar, Local(17, 10)).EscalateToLevel.Should().Be(2);   // daily repeat
    }

    [Fact]
    public void Due_today_reminds_at_once_and_an_inactive_assignee_escalates_at_once()
    {
        var policy = ActionReminderPolicy.Default(Priorities.High);
        var due = Open(Priorities.High, Local(15, 9), new DateOnly(2026, 12, 15));
        ActionReminderSchedule.Next(due, policy, Calendar, Local(15, 9, 15)).Remind.Should().BeTrue();

        var action = Open(Priorities.High, Local(15, 9));
        ActionReminderSchedule.Next(action, policy, Calendar, Local(15, 9, 15), assigneeActive: false)
            .Should().Be(new ReminderStep(false, 1));
    }

    [Fact]
    public void Disabled_priorities_and_resolved_actions_send_nothing()
    {
        var low = Open(Priorities.Low, Local(1, 10));
        ActionReminderSchedule.Next(low, ActionReminderPolicy.Default(Priorities.Low), Calendar, Local(15, 10)).Any.Should().BeFalse();

        var done = Open(Priorities.Urgent, Local(1, 10));
        done.Resolve(PendingAction.OutcomeActed, Local(2, 10));
        ActionReminderSchedule.Next(done, ActionReminderPolicy.Default(Priorities.Urgent), Calendar, Local(15, 10)).Any.Should().BeFalse();
    }

    [Theory]
    [InlineData("/tasks/1", true)]
    [InlineData("/", true)]
    [InlineData("//evil.example", false)]
    [InlineData("/\\evil.example", false)]
    [InlineData("https://evil.example", false)]
    [InlineData("/a\nb", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_in_app_paths_are_kept_as_links(string? link, bool kept) =>
        Notification.IsInAppPath(link).Should().Be(kept);
}
