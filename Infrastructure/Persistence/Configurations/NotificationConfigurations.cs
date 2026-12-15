using System.Text.Json;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Infrastructure.Persistence.Configurations;

/// <summary>Feature 04 tables (04-schema §2–5, 09 §7).</summary>
internal sealed class NotificationEventConfiguration : IEntityTypeConfiguration<NotificationEvent>
{
    public void Configure(EntityTypeBuilder<NotificationEvent> b)
    {
        b.ToTable("notification_events", t =>
            t.HasCheckConstraint("ck_notification_events_payload_size", "octet_length(payload::text) <= 8192"));
        b.HasKey(x => x.Id).HasName("pk_notification_events");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.Type).HasColumnName("type").HasMaxLength(80).IsRequired();
        b.Property(x => x.ActorUserId).HasColumnName("actor_user_id");
        b.Property(x => x.Payload).HasColumnName("payload").HasColumnType("jsonb").IsRequired();
        b.Property(x => x.DedupeKey).HasColumnName("dedupe_key").HasMaxLength(200);
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.Property(x => x.ProcessedAtUtc).HasColumnName("processed_at_utc");
        b.Property(x => x.RecipientCount).HasColumnName("recipient_count");
        b.Property(x => x.Attempts).HasColumnName("attempts").HasDefaultValue((short)0);
        b.Property(x => x.LastError).HasColumnName("last_error").HasMaxLength(500);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ActorUserId)
            .HasConstraintName("fk_notification_events_actor").OnDelete(DeleteBehavior.SetNull);
        b.HasIndex(x => x.CreatedAtUtc).HasFilter("processed_at_utc IS NULL").HasDatabaseName("ix_notification_events_pending");
        b.HasIndex(x => x.ActorUserId).HasDatabaseName("ix_notification_events_actor_user_id");
    }
}

internal sealed class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> b)
    {
        b.ToTable("notifications", t =>
            t.HasCheckConstraint("ck_notifications_link", "link IS NULL OR link LIKE '/%'"));
        b.HasKey(x => x.Id).HasName("pk_notifications");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.RecipientUserId).HasColumnName("recipient_user_id");
        b.Property(x => x.EventId).HasColumnName("event_id");
        b.Property(x => x.Type).HasColumnName("type").HasMaxLength(80).IsRequired();
        b.Property(x => x.Category).HasColumnName("category").HasMaxLength(40).IsRequired();
        b.Property(x => x.Title).HasColumnName("title").HasMaxLength(200).IsRequired();
        b.Property(x => x.Body).HasColumnName("body").HasMaxLength(1000);
        b.Property(x => x.Link).HasColumnName("link").HasMaxLength(300);
        b.Property(x => x.SubjectKind).HasColumnName("subject_kind").HasMaxLength(40);
        b.Property(x => x.SubjectId).HasColumnName("subject_id").HasMaxLength(64);
        b.Property(x => x.ActorUserId).HasColumnName("actor_user_id");
        b.Property(x => x.IsHighPriority).HasColumnName("is_high_priority").HasDefaultValue(false);
        b.Property(x => x.DedupeKey).HasColumnName("dedupe_key").HasMaxLength(260);
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.Property(x => x.ReadAtUtc).HasColumnName("read_at_utc");
        b.Property(x => x.DeletedAtUtc).HasColumnName("deleted_at_utc");
        b.Ignore(x => x.IsRead);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.RecipientUserId)
            .HasConstraintName("fk_notifications_recipient").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<NotificationEvent>().WithMany().HasForeignKey(x => x.EventId)
            .HasConstraintName("fk_notifications_event").OnDelete(DeleteBehavior.SetNull);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ActorUserId)
            .HasConstraintName("fk_notifications_actor").OnDelete(DeleteBehavior.SetNull);
        b.HasIndex(x => new { x.RecipientUserId, x.CreatedAtUtc }).IsDescending(false, true)
            .HasFilter("deleted_at_utc IS NULL").HasDatabaseName("ix_notifications_recipient_created");
        b.HasIndex(x => x.RecipientUserId).HasFilter("read_at_utc IS NULL AND deleted_at_utc IS NULL")
            .HasDatabaseName("ix_notifications_recipient_unread");
        b.HasIndex(x => new { x.RecipientUserId, x.Link }).HasFilter("read_at_utc IS NULL")
            .HasDatabaseName("ix_notifications_recipient_link");
        b.HasIndex(x => new { x.DedupeKey, x.CreatedAtUtc }).HasFilter("dedupe_key IS NOT NULL")
            .HasDatabaseName("ix_notifications_dedupe_key");
        b.HasIndex(x => x.EventId).HasDatabaseName("ix_notifications_event_id");
        b.HasIndex(x => x.ActorUserId).HasDatabaseName("ix_notifications_actor_user_id");
    }
}

internal sealed class EmailDeliveryConfiguration : IEntityTypeConfiguration<EmailDelivery>
{
    public void Configure(EntityTypeBuilder<EmailDelivery> b)
    {
        b.ToTable("email_deliveries", t =>
        {
            t.HasCheckConstraint("ck_email_deliveries_status", "status IN ('queued','sending','retrying','sent','failed')");
            t.HasCheckConstraint("ck_email_deliveries_language", "language IN ('ar','en')");
        });
        b.HasKey(x => x.Id).HasName("pk_email_deliveries");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.RecipientUserId).HasColumnName("recipient_user_id");
        b.Property(x => x.EventId).HasColumnName("event_id");
        b.Property(x => x.Type).HasColumnName("type").HasMaxLength(80).IsRequired();
        b.Property(x => x.ToAddress).HasColumnName("to_address").HasMaxLength(256).IsRequired();
        b.Property(x => x.Language).HasColumnName("language").HasMaxLength(2).IsRequired();
        b.Property(x => x.Subject).HasColumnName("subject").HasMaxLength(300).IsRequired();
        b.Property(x => x.HtmlBody).HasColumnName("html_body");
        b.Property(x => x.Status).HasColumnName("status").HasMaxLength(12).IsRequired();
        b.Property(x => x.Attempts).HasColumnName("attempts").HasDefaultValue((short)0);
        b.Property(x => x.NextAttemptAtUtc).HasColumnName("next_attempt_at_utc");
        b.Property(x => x.ClaimedAtUtc).HasColumnName("claimed_at_utc");
        b.Property(x => x.LastError).HasColumnName("last_error").HasMaxLength(500);
        b.Property(x => x.DedupeKey).HasColumnName("dedupe_key").HasMaxLength(260);
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.Property(x => x.SentAtUtc).HasColumnName("sent_at_utc");
        b.Property(x => x.ResentById).HasColumnName("resent_by_id");
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.RecipientUserId)
            .HasConstraintName("fk_email_deliveries_recipient").OnDelete(DeleteBehavior.SetNull);
        b.HasOne<NotificationEvent>().WithMany().HasForeignKey(x => x.EventId)
            .HasConstraintName("fk_email_deliveries_event").OnDelete(DeleteBehavior.SetNull);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ResentById)
            .HasConstraintName("fk_email_deliveries_resent_by").OnDelete(DeleteBehavior.SetNull);
        b.HasIndex(x => x.NextAttemptAtUtc).HasFilter("status IN ('queued','retrying')").HasDatabaseName("ix_email_deliveries_due");
        b.HasIndex(x => new { x.Status, x.CreatedAtUtc }).IsDescending(false, true).HasDatabaseName("ix_email_deliveries_status_created");
        b.HasIndex(x => new { x.RecipientUserId, x.CreatedAtUtc }).IsDescending(false, true).HasDatabaseName("ix_email_deliveries_recipient");
        b.HasIndex(x => new { x.DedupeKey, x.CreatedAtUtc }).HasFilter("dedupe_key IS NOT NULL").HasDatabaseName("ix_email_deliveries_dedupe_key");
        b.HasIndex(x => x.EventId).HasDatabaseName("ix_email_deliveries_event_id");
        b.HasIndex(x => x.ResentById).HasDatabaseName("ix_email_deliveries_resent_by_id");
    }
}

internal sealed class NotificationTypeSettingConfiguration : IEntityTypeConfiguration<NotificationTypeSetting>
{
    public void Configure(EntityTypeBuilder<NotificationTypeSetting> b)
    {
        b.ToTable("notification_type_settings", t =>
            t.HasCheckConstraint("ck_notification_type_settings_channel", "channel IN ('in_app','email')"));
        b.HasKey(x => new { x.Type, x.Channel }).HasName("pk_notification_type_settings");
        b.Property(x => x.Type).HasColumnName("type").HasMaxLength(80);
        b.Property(x => x.Channel).HasColumnName("channel").HasMaxLength(10);
        b.Property(x => x.IsEnabled).HasColumnName("is_enabled");
        b.Property(x => x.IsLocked).HasColumnName("is_locked").HasDefaultValue(false);
        b.Property(x => x.UpdatedById).HasColumnName("updated_by_id");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UpdatedById)
            .HasConstraintName("fk_notification_type_settings_updated_by").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.UpdatedById).HasDatabaseName("ix_notification_type_settings_updated_by_id");
    }
}

internal sealed class UserNotificationPreferenceConfiguration : IEntityTypeConfiguration<UserNotificationPreference>
{
    public void Configure(EntityTypeBuilder<UserNotificationPreference> b)
    {
        b.ToTable("user_notification_preferences", t =>
            t.HasCheckConstraint("ck_user_notification_preferences_channel", "channel IN ('in_app','email')"));
        b.HasKey(x => new { x.UserId, x.Type, x.Channel }).HasName("pk_user_notification_preferences");
        b.Property(x => x.UserId).HasColumnName("user_id");
        b.Property(x => x.Type).HasColumnName("type").HasMaxLength(80);
        b.Property(x => x.Channel).HasColumnName("channel").HasMaxLength(10);
        b.Property(x => x.IsEnabled).HasColumnName("is_enabled");
        b.Property(x => x.UpdatedById).HasColumnName("updated_by_id");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId)
            .HasConstraintName("fk_user_notification_preferences_user").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UpdatedById)
            .HasConstraintName("fk_user_notification_preferences_updated_by").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.Type, x.Channel }).HasDatabaseName("ix_user_notification_preferences_type");
        b.HasIndex(x => x.UpdatedById).HasDatabaseName("ix_user_notification_preferences_updated_by_id");
    }
}

internal sealed class UserNotificationSettingsConfiguration : IEntityTypeConfiguration<UserNotificationSettings>
{
    public void Configure(EntityTypeBuilder<UserNotificationSettings> b)
    {
        b.ToTable("user_notification_settings");
        b.HasKey(x => x.UserId).HasName("pk_user_notification_settings");
        b.Property(x => x.UserId).HasColumnName("user_id").ValueGeneratedNever();
        b.Property(x => x.PauseAllEmail).HasColumnName("pause_all_email").HasDefaultValue(false);
        b.Property(x => x.UpdatedById).HasColumnName("updated_by_id");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId)
            .HasConstraintName("fk_user_notification_settings_user").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UpdatedById)
            .HasConstraintName("fk_user_notification_settings_updated_by").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.UpdatedById).HasDatabaseName("ix_user_notification_settings_updated_by_id");
    }
}

internal sealed class PendingActionConfiguration : IEntityTypeConfiguration<PendingAction>
{
    public void Configure(EntityTypeBuilder<PendingAction> b)
    {
        b.ToTable("pending_actions", t =>
        {
            t.HasCheckConstraint("ck_pending_actions_priority", "priority IN ('low','medium','high','urgent')");
            t.HasCheckConstraint("ck_pending_actions_outcome", "outcome IS NULL OR outcome IN ('acted','reassigned','cancelled')");
            t.HasCheckConstraint("ck_pending_actions_link", "link LIKE '/%'");
        });
        b.HasKey(x => x.Id).HasName("pk_pending_actions");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.Kind).HasColumnName("kind").HasMaxLength(40).IsRequired();
        b.Property(x => x.SubjectId).HasColumnName("subject_id").HasMaxLength(64).IsRequired();
        b.Property(x => x.Reference).HasColumnName("reference").HasMaxLength(60).IsRequired();
        b.Property(x => x.TitleEn).HasColumnName("title_en").HasMaxLength(300).IsRequired();
        b.Property(x => x.TitleAr).HasColumnName("title_ar").HasMaxLength(300).IsRequired();
        b.Property(x => x.Link).HasColumnName("link").HasMaxLength(300).IsRequired();
        b.Property(x => x.AssigneeUserId).HasColumnName("assignee_user_id");
        b.Property(x => x.AssignedByUserId).HasColumnName("assigned_by_user_id");
        b.Property(x => x.Priority).HasColumnName("priority").HasMaxLength(10).IsRequired();
        b.Property(x => x.DueDate).HasColumnName("due_date");
        b.Property(x => x.OpenedAtUtc).HasColumnName("opened_at_utc");
        b.Property(x => x.PriorityChangedAtUtc).HasColumnName("priority_changed_at_utc");
        b.Property(x => x.ResolvedAtUtc).HasColumnName("resolved_at_utc");
        b.Property(x => x.Outcome).HasColumnName("outcome").HasMaxLength(12);
        b.Property(x => x.ReminderCount).HasColumnName("reminder_count").HasDefaultValue((short)0);
        b.Property(x => x.EscalationLevel).HasColumnName("escalation_level").HasDefaultValue((short)0);
        b.Property(x => x.LastRemindedAtUtc).HasColumnName("last_reminded_at_utc");
        b.Property(x => x.LastEscalatedAtUtc).HasColumnName("last_escalated_at_utc");
        b.Ignore(x => x.IsOpen);
        b.Ignore(x => x.ClockStartUtc);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.AssigneeUserId)
            .HasConstraintName("fk_pending_actions_assignee").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.AssignedByUserId)
            .HasConstraintName("fk_pending_actions_assigned_by").OnDelete(DeleteBehavior.SetNull);
        b.HasIndex(x => new { x.Kind, x.SubjectId, x.AssigneeUserId }).IsUnique()
            .HasFilter("resolved_at_utc IS NULL").HasDatabaseName("ux_pending_actions_open");
        b.HasIndex(x => new { x.Priority, x.OpenedAtUtc }).HasFilter("resolved_at_utc IS NULL")
            .HasDatabaseName("ix_pending_actions_open_priority");
        b.HasIndex(x => x.AssigneeUserId).HasFilter("resolved_at_utc IS NULL").HasDatabaseName("ix_pending_actions_assignee_open");
        b.HasIndex(x => x.AssignedByUserId).HasDatabaseName("ix_pending_actions_assigned_by_user_id");
    }
}

internal sealed class ActionReminderPolicyConfiguration : IEntityTypeConfiguration<ActionReminderPolicy>
{
    public void Configure(EntityTypeBuilder<ActionReminderPolicy> b)
    {
        b.ToTable("action_reminder_policies", t =>
        {
            t.HasCheckConstraint("ck_action_reminder_policies_priority", "priority IN ('low','medium','high','urgent')");
            t.HasCheckConstraint("ck_action_reminder_policies_timing", "timing IN ('working_time','any_time')");
            t.HasCheckConstraint("ck_action_reminder_policies_times",
                "first_after_minutes >= 30 AND repeat_every_minutes >= 60 AND (escalate_after_minutes IS NULL OR escalate_after_minutes >= first_after_minutes)");
        });
        b.HasKey(x => x.Priority).HasName("pk_action_reminder_policies");
        b.Property(x => x.Priority).HasColumnName("priority").HasMaxLength(10);
        b.Property(x => x.IsEnabled).HasColumnName("is_enabled");
        b.Property(x => x.Timing).HasColumnName("timing").HasMaxLength(12).HasDefaultValue(ReminderTimings.WorkingTime);
        b.Property(x => x.FirstAfterMinutes).HasColumnName("first_after_minutes");
        b.Property(x => x.RepeatEveryMinutes).HasColumnName("repeat_every_minutes");
        b.Property(x => x.EscalateAfterMinutes).HasColumnName("escalate_after_minutes");
        b.PrimitiveCollection(x => x.EscalationRoleIds).HasColumnName("escalation_role_ids");
        b.PrimitiveCollection(x => x.SecondEscalationRoleIds).HasColumnName("second_escalation_role_ids");
        b.Property(x => x.NotifyAssigner).HasColumnName("notify_assigner").HasDefaultValue(true);
        b.Property(x => x.UpdatedById).HasColumnName("updated_by_id");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        b.Ignore(x => x.IsDefault);
        b.Ignore(x => x.DefaultEscalationRoles);
        b.Ignore(x => x.DefaultSecondEscalationRoles);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UpdatedById)
            .HasConstraintName("fk_action_reminder_policies_updated_by").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.UpdatedById).HasDatabaseName("ix_action_reminder_policies_updated_by_id");
    }
}

internal sealed class WorkingTimeSettingsConfiguration : IEntityTypeConfiguration<WorkingTimeSettings>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public void Configure(EntityTypeBuilder<WorkingTimeSettings> b)
    {
        b.ToTable("working_time_settings", t => t.HasCheckConstraint("ck_working_time_settings_single_row", "id = 1"));
        b.HasKey(x => x.Id).HasName("pk_working_time_settings");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.TimeZone).HasColumnName("time_zone").HasMaxLength(60).IsRequired();
        b.Property(x => x.Week).HasColumnName("week").HasColumnType("jsonb")
            .HasConversion(
                v => JsonSerializer.Serialize(v, Json),
                v => JsonSerializer.Deserialize<List<WorkingDay>>(v, Json) ?? new List<WorkingDay>(),
                new ValueComparer<List<WorkingDay>>(
                    (a, c) => a!.SequenceEqual(c!),
                    v => v.Aggregate(0, (h, d) => HashCode.Combine(h, d.GetHashCode())),
                    v => v.ToList()));
        b.Property(x => x.UpdatedById).HasColumnName("updated_by_id");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UpdatedById)
            .HasConstraintName("fk_working_time_settings_updated_by").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.UpdatedById).HasDatabaseName("ix_working_time_settings_updated_by_id");
    }
}

internal sealed class NonWorkingDayConfiguration : IEntityTypeConfiguration<NonWorkingDay>
{
    public void Configure(EntityTypeBuilder<NonWorkingDay> b)
    {
        b.ToTable("non_working_days");
        b.HasKey(x => x.Date).HasName("pk_non_working_days");
        b.Property(x => x.Date).HasColumnName("date");
        b.Property(x => x.LabelEn).HasColumnName("label_en").HasMaxLength(100).IsRequired();
        b.Property(x => x.LabelAr).HasColumnName("label_ar").HasMaxLength(100).IsRequired();
        b.Property(x => x.CreatedById).HasColumnName("created_by_id");
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CreatedById)
            .HasConstraintName("fk_non_working_days_created_by").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.CreatedById).HasDatabaseName("ix_non_working_days_created_by_id");
    }
}
