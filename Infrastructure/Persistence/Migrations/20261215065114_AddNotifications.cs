using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261215065114_AddNotifications : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "action_reminder_policies",
            schema: "lawms",
            columns: table => new
            {
                priority = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                is_enabled = table.Column<bool>(type: "boolean", nullable: false),
                timing = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false, defaultValue: "working_time"),
                first_after_minutes = table.Column<int>(type: "integer", nullable: false),
                repeat_every_minutes = table.Column<int>(type: "integer", nullable: false),
                escalate_after_minutes = table.Column<int>(type: "integer", nullable: true),
                escalation_role_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                second_escalation_role_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                notify_assigner = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                updated_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_action_reminder_policies", x => x.priority);
                table.CheckConstraint("ck_action_reminder_policies_priority", "priority IN ('low','medium','high','urgent')");
                table.CheckConstraint("ck_action_reminder_policies_times", "first_after_minutes >= 30 AND repeat_every_minutes >= 60 AND (escalate_after_minutes IS NULL OR escalate_after_minutes >= first_after_minutes)");
                table.CheckConstraint("ck_action_reminder_policies_timing", "timing IN ('working_time','any_time')");
                table.ForeignKey(
                    name: "fk_action_reminder_policies_updated_by",
                    column: x => x.updated_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "non_working_days",
            schema: "lawms",
            columns: table => new
            {
                date = table.Column<DateOnly>(type: "date", nullable: false),
                label_en = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                label_ar = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                created_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_non_working_days", x => x.date);
                table.ForeignKey(
                    name: "fk_non_working_days_created_by",
                    column: x => x.created_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "notification_events",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                type = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                actor_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                payload = table.Column<string>(type: "jsonb", nullable: false),
                dedupe_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                processed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                recipient_count = table.Column<int>(type: "integer", nullable: true),
                attempts = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)0),
                last_error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_notification_events", x => x.id);
                table.CheckConstraint("ck_notification_events_payload_size", "octet_length(payload::text) <= 8192");
                table.ForeignKey(
                    name: "fk_notification_events_actor",
                    column: x => x.actor_user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "notification_type_settings",
            schema: "lawms",
            columns: table => new
            {
                type = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                channel = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                is_enabled = table.Column<bool>(type: "boolean", nullable: false),
                is_locked = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                updated_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_notification_type_settings", x => new { x.type, x.channel });
                table.CheckConstraint("ck_notification_type_settings_channel", "channel IN ('in_app','email')");
                table.ForeignKey(
                    name: "fk_notification_type_settings_updated_by",
                    column: x => x.updated_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "pending_actions",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                subject_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                reference = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                title_en = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                title_ar = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                link = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                assignee_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                assigned_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                priority = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                due_date = table.Column<DateOnly>(type: "date", nullable: true),
                opened_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                priority_changed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                resolved_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                outcome = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: true),
                reminder_count = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)0),
                escalation_level = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)0),
                last_reminded_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                last_escalated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_pending_actions", x => x.id);
                table.CheckConstraint("ck_pending_actions_link", "link LIKE '/%'");
                table.CheckConstraint("ck_pending_actions_outcome", "outcome IS NULL OR outcome IN ('acted','reassigned','cancelled')");
                table.CheckConstraint("ck_pending_actions_priority", "priority IN ('low','medium','high','urgent')");
                table.ForeignKey(
                    name: "fk_pending_actions_assigned_by",
                    column: x => x.assigned_by_user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_pending_actions_assignee",
                    column: x => x.assignee_user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "user_notification_preferences",
            schema: "lawms",
            columns: table => new
            {
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                type = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                channel = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                is_enabled = table.Column<bool>(type: "boolean", nullable: false),
                updated_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_user_notification_preferences", x => new { x.user_id, x.type, x.channel });
                table.CheckConstraint("ck_user_notification_preferences_channel", "channel IN ('in_app','email')");
                table.ForeignKey(
                    name: "fk_user_notification_preferences_updated_by",
                    column: x => x.updated_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_user_notification_preferences_user",
                    column: x => x.user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "user_notification_settings",
            schema: "lawms",
            columns: table => new
            {
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                pause_all_email = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                updated_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_user_notification_settings", x => x.user_id);
                table.ForeignKey(
                    name: "fk_user_notification_settings_updated_by",
                    column: x => x.updated_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_user_notification_settings_user",
                    column: x => x.user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "working_time_settings",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<short>(type: "smallint", nullable: false),
                time_zone = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                week = table.Column<string>(type: "jsonb", nullable: false),
                updated_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_working_time_settings", x => x.id);
                table.CheckConstraint("ck_working_time_settings_single_row", "id = 1");
                table.ForeignKey(
                    name: "fk_working_time_settings_updated_by",
                    column: x => x.updated_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "email_deliveries",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                recipient_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                event_id = table.Column<Guid>(type: "uuid", nullable: true),
                type = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                to_address = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                language = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                subject = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                html_body = table.Column<string>(type: "text", nullable: true),
                status = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                attempts = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)0),
                next_attempt_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                claimed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                last_error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                dedupe_key = table.Column<string>(type: "character varying(260)", maxLength: 260, nullable: true),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                sent_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                resent_by_id = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_email_deliveries", x => x.id);
                table.CheckConstraint("ck_email_deliveries_language", "language IN ('ar','en')");
                table.CheckConstraint("ck_email_deliveries_status", "status IN ('queued','sending','retrying','sent','failed')");
                table.ForeignKey(
                    name: "fk_email_deliveries_event",
                    column: x => x.event_id,
                    principalSchema: "lawms",
                    principalTable: "notification_events",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_email_deliveries_recipient",
                    column: x => x.recipient_user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_email_deliveries_resent_by",
                    column: x => x.resent_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "notifications",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                recipient_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                event_id = table.Column<Guid>(type: "uuid", nullable: true),
                type = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                category = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                body = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                link = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                subject_kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                subject_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                actor_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                is_high_priority = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                dedupe_key = table.Column<string>(type: "character varying(260)", maxLength: 260, nullable: true),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                read_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                deleted_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_notifications", x => x.id);
                table.CheckConstraint("ck_notifications_link", "link IS NULL OR link LIKE '/%'");
                table.ForeignKey(
                    name: "fk_notifications_actor",
                    column: x => x.actor_user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_notifications_event",
                    column: x => x.event_id,
                    principalSchema: "lawms",
                    principalTable: "notification_events",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_notifications_recipient",
                    column: x => x.recipient_user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_action_reminder_policies_updated_by_id",
            schema: "lawms",
            table: "action_reminder_policies",
            column: "updated_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_email_deliveries_dedupe_key",
            schema: "lawms",
            table: "email_deliveries",
            columns: new[] { "dedupe_key", "created_at_utc" },
            filter: "dedupe_key IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_email_deliveries_due",
            schema: "lawms",
            table: "email_deliveries",
            column: "next_attempt_at_utc",
            filter: "status IN ('queued','retrying')");

        migrationBuilder.CreateIndex(
            name: "ix_email_deliveries_event_id",
            schema: "lawms",
            table: "email_deliveries",
            column: "event_id");

        migrationBuilder.CreateIndex(
            name: "ix_email_deliveries_recipient",
            schema: "lawms",
            table: "email_deliveries",
            columns: new[] { "recipient_user_id", "created_at_utc" },
            descending: new[] { false, true });

        migrationBuilder.CreateIndex(
            name: "ix_email_deliveries_resent_by_id",
            schema: "lawms",
            table: "email_deliveries",
            column: "resent_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_email_deliveries_status_created",
            schema: "lawms",
            table: "email_deliveries",
            columns: new[] { "status", "created_at_utc" },
            descending: new[] { false, true });

        migrationBuilder.CreateIndex(
            name: "ix_non_working_days_created_by_id",
            schema: "lawms",
            table: "non_working_days",
            column: "created_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_notification_events_actor_user_id",
            schema: "lawms",
            table: "notification_events",
            column: "actor_user_id");

        migrationBuilder.CreateIndex(
            name: "ix_notification_events_pending",
            schema: "lawms",
            table: "notification_events",
            column: "created_at_utc",
            filter: "processed_at_utc IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_notification_type_settings_updated_by_id",
            schema: "lawms",
            table: "notification_type_settings",
            column: "updated_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_notifications_actor_user_id",
            schema: "lawms",
            table: "notifications",
            column: "actor_user_id");

        migrationBuilder.CreateIndex(
            name: "ix_notifications_dedupe_key",
            schema: "lawms",
            table: "notifications",
            columns: new[] { "dedupe_key", "created_at_utc" },
            filter: "dedupe_key IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_notifications_event_id",
            schema: "lawms",
            table: "notifications",
            column: "event_id");

        migrationBuilder.CreateIndex(
            name: "ix_notifications_recipient_created",
            schema: "lawms",
            table: "notifications",
            columns: new[] { "recipient_user_id", "created_at_utc" },
            descending: new[] { false, true },
            filter: "deleted_at_utc IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_notifications_recipient_link",
            schema: "lawms",
            table: "notifications",
            columns: new[] { "recipient_user_id", "link" },
            filter: "read_at_utc IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_notifications_recipient_unread",
            schema: "lawms",
            table: "notifications",
            column: "recipient_user_id",
            filter: "read_at_utc IS NULL AND deleted_at_utc IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_pending_actions_assigned_by_user_id",
            schema: "lawms",
            table: "pending_actions",
            column: "assigned_by_user_id");

        migrationBuilder.CreateIndex(
            name: "ix_pending_actions_assignee_open",
            schema: "lawms",
            table: "pending_actions",
            column: "assignee_user_id",
            filter: "resolved_at_utc IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_pending_actions_open_priority",
            schema: "lawms",
            table: "pending_actions",
            columns: new[] { "priority", "opened_at_utc" },
            filter: "resolved_at_utc IS NULL");

        migrationBuilder.CreateIndex(
            name: "ux_pending_actions_open",
            schema: "lawms",
            table: "pending_actions",
            columns: new[] { "kind", "subject_id", "assignee_user_id" },
            unique: true,
            filter: "resolved_at_utc IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_user_notification_preferences_type",
            schema: "lawms",
            table: "user_notification_preferences",
            columns: new[] { "type", "channel" });

        migrationBuilder.CreateIndex(
            name: "ix_user_notification_preferences_updated_by_id",
            schema: "lawms",
            table: "user_notification_preferences",
            column: "updated_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_user_notification_settings_updated_by_id",
            schema: "lawms",
            table: "user_notification_settings",
            column: "updated_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_working_time_settings_updated_by_id",
            schema: "lawms",
            table: "working_time_settings",
            column: "updated_by_id");

        // Feature 03 audit alert history moves into the email delivery log (feature 04, 04-schema §9), then the old table goes.
        migrationBuilder.Sql(CopyAuditAlertsSql);
        migrationBuilder.DropTable(
            name: "audit_alerts",
            schema: "lawms");

        migrationBuilder.Sql(GrantNewPermissionsSql);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "action_reminder_policies",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "email_deliveries",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "non_working_days",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "notification_type_settings",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "notifications",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "pending_actions",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "user_notification_preferences",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "user_notification_settings",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "working_time_settings",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "notification_events",
            schema: "lawms");

        migrationBuilder.CreateTable(
            name: "audit_alerts",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                attempts = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)0),
                audit_log_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                last_error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                recipient_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                sent_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_audit_alerts", x => x.id);
                table.CheckConstraint("ck_audit_alerts_status", "status IN ('queued','sent','failed')");
                table.ForeignKey(
                    name: "fk_audit_alerts_recipient",
                    column: x => x.recipient_user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_audit_alerts_recipient_user_id",
            schema: "lawms",
            table: "audit_alerts",
            column: "recipient_user_id");

        migrationBuilder.CreateIndex(
            name: "ix_audit_alerts_status",
            schema: "lawms",
            table: "audit_alerts",
            columns: new[] { "status", "created_at_utc" },
            filter: "status <> 'sent'");
    }

    private const string CopyAuditAlertsSql = """
        INSERT INTO lawms.email_deliveries
            (id, recipient_user_id, event_id, type, to_address, language, subject, html_body, status, attempts,
             next_attempt_at_utc, claimed_at_utc, last_error, dedupe_key, created_at_utc, sent_at_utc, resent_by_id)
        SELECT a.id, a.recipient_user_id, NULL, 'audit.alert', left(u.email, 256),
               CASE WHEN u.preferred_language = 'ar' THEN 'ar' ELSE 'en' END,
               CASE WHEN u.preferred_language = 'ar' THEN 'تنبيه تدقيق' ELSE 'Audit alert' END,
               NULL,
               CASE WHEN a.status = 'sent' THEN 'sent' ELSE 'failed' END,
               a.attempts, a.created_at_utc, NULL,
               CASE WHEN a.status = 'sent' THEN NULL ELSE coalesce(a.last_error, 'Not sent before the upgrade.') END,
               NULL, a.created_at_utc, a.sent_at_utc, NULL
          FROM lawms.audit_alerts a
          JOIN lawms.users u ON u.id = a.recipient_user_id
         WHERE u.email IS NOT NULL;
        """;

    private const string GrantNewPermissionsSql = """
        WITH grants(role_name, permission, grp, display_name) AS (VALUES
            ('admin', 'notifications.configure',                'notifications', 'Manage notification settings'),
            ('admin', 'notifications.manage_user_preferences',  'notifications', 'Manage users'' notification preferences'),
            ('admin', 'notifications.view_deliveries',          'notifications', 'View email delivery log')),
        added AS (
            INSERT INTO lawms.role_claims (role_id, claim_type, claim_value, "group", display_name, description)
            SELECT r.id, 'permissions', g.permission, g.grp, g.display_name,
                   'Allows the user to perform the ' || chr(39) || g.display_name || chr(39) || ' action.'
              FROM grants g JOIN lawms.roles r ON r.name = g.role_name AND r.is_system
            ON CONFLICT (role_id, claim_type, claim_value) DO NOTHING
            RETURNING role_id)
        UPDATE lawms.users u
           SET security_stamp = replace(gen_random_uuid()::text, '-', ''),
               concurrency_stamp = replace(gen_random_uuid()::text, '-', '')
         WHERE EXISTS (SELECT 1 FROM lawms.user_roles ur WHERE ur.user_id = u.id AND ur.role_id IN (SELECT role_id FROM added));
        """;
}
