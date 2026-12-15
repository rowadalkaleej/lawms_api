using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Persistence.Migrations;

/// <summary>Feature 06: tasks, task series, checklist, review groups, attachments, settings, calendar events (04-schema).</summary>
public partial class _20261215184119_AddTasksAndCalendar : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "calendar_events",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                work_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                type = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                event_date = table.Column<DateOnly>(type: "date", nullable: false),
                start_time = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                end_time = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                location_note = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                source_note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                frequency = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                day_value = table.Column<short>(type: "smallint", nullable: true),
                repeat_until = table.Column<DateOnly>(type: "date", nullable: true),
                status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                cancel_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                cancelled_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                verification = table.Column<string>(type: "character varying(15)", maxLength: 15, nullable: true),
                verifier_id = table.Column<Guid>(type: "uuid", nullable: true),
                verified_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                verification_note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                created_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_calendar_events", x => x.id);
                table.CheckConstraint("ck_calendar_events_cancel", "(status = 'cancelled') = (cancelled_at_utc IS NOT NULL)");
                table.CheckConstraint("ck_calendar_events_legal", "((type = 'legal_date') = (verification IS NOT NULL)) AND (type <> 'legal_date' OR (source_note IS NOT NULL AND verifier_id IS NOT NULL))");
                table.CheckConstraint("ck_calendar_events_repeat", "(frequency IS NULL AND day_value IS NULL AND repeat_until IS NULL) OR (frequency = 'weekly' AND day_value BETWEEN 0 AND 6) OR (frequency = 'monthly' AND day_value BETWEEN 1 AND 31)");
                table.CheckConstraint("ck_calendar_events_status", "status IN ('scheduled','cancelled')");
                table.CheckConstraint("ck_calendar_events_time", "(start_time IS NULL AND end_time IS NULL) OR (start_time IS NOT NULL AND (end_time IS NULL OR end_time > start_time))");
                table.CheckConstraint("ck_calendar_events_type", "type IN ('meeting','follow_up','legal_date')");
                table.CheckConstraint("ck_calendar_events_verification", "verification IN ('not_verified','verified')");
                table.CheckConstraint("ck_calendar_events_verifier", "verifier_id IS DISTINCT FROM created_by_id");
                table.ForeignKey(
                    name: "fk_calendar_events_created_by",
                    column: x => x.created_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_calendar_events_verifier",
                    column: x => x.verifier_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_calendar_events_work_items",
                    column: x => x.work_item_id,
                    principalSchema: "lawms",
                    principalTable: "work_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "task_series",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                work_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                frequency = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                day_value = table.Column<short>(type: "smallint", nullable: false),
                next_due_date = table.Column<DateOnly>(type: "date", nullable: false),
                ends_on = table.Column<DateOnly>(type: "date", nullable: true),
                template = table.Column<string>(type: "jsonb", nullable: false),
                active = table.Column<bool>(type: "boolean", nullable: false),
                stopped_reason = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                created_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_task_series", x => x.id);
                table.CheckConstraint("ck_task_series_day", "(frequency = 'weekly' AND day_value BETWEEN 0 AND 6) OR (frequency = 'monthly' AND day_value BETWEEN 1 AND 31)");
                table.CheckConstraint("ck_task_series_frequency", "frequency IN ('weekly','monthly')");
                table.ForeignKey(
                    name: "fk_task_series_created_by",
                    column: x => x.created_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_task_series_work_items",
                    column: x => x.work_item_id,
                    principalSchema: "lawms",
                    principalTable: "work_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "task_settings",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false),
                due_soon_working_days = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)2),
                board_done_days = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)14),
                recurrence_lead_days = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)7),
                default_requires_review = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                updated_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_task_settings", x => x.id);
                table.CheckConstraint("ck_task_settings_board_done", "board_done_days BETWEEN 1 AND 90");
                table.CheckConstraint("ck_task_settings_due_soon", "due_soon_working_days BETWEEN 0 AND 10");
                table.CheckConstraint("ck_task_settings_lead", "recurrence_lead_days BETWEEN 1 AND 60");
                table.CheckConstraint("ck_task_settings_singleton", "id = 1");
                table.ForeignKey(
                    name: "fk_task_settings_updated_by",
                    column: x => x.updated_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "calendar_event_people",
            schema: "lawms",
            columns: table => new
            {
                event_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                added_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_calendar_event_people", x => new { x.event_id, x.user_id });
                table.ForeignKey(
                    name: "fk_calendar_event_people_events",
                    column: x => x.event_id,
                    principalSchema: "lawms",
                    principalTable: "calendar_events",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_calendar_event_people_users",
                    column: x => x.user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "tasks",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                reference = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                reference_year = table.Column<int>(type: "integer", nullable: false),
                reference_number = table.Column<int>(type: "integer", nullable: false),
                work_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                parent_id = table.Column<Guid>(type: "uuid", nullable: true),
                series_id = table.Column<Guid>(type: "uuid", nullable: true),
                title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                description = table.Column<string>(type: "text", nullable: true),
                type_id = table.Column<Guid>(type: "uuid", nullable: false),
                priority = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                complexity = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                status = table.Column<string>(type: "character varying(15)", maxLength: 15, nullable: false),
                release_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                released_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                assignee_id = table.Column<Guid>(type: "uuid", nullable: true),
                assigned_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                requires_review = table.Column<bool>(type: "boolean", nullable: false),
                reviewer_id = table.Column<Guid>(type: "uuid", nullable: true),
                reviewed_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                rework_count = table.Column<short>(type: "smallint", nullable: false),
                start_date = table.Column<DateOnly>(type: "date", nullable: false),
                due_date = table.Column<DateOnly>(type: "date", nullable: true),
                original_due_date = table.Column<DateOnly>(type: "date", nullable: true),
                estimated_hours = table.Column<decimal>(type: "numeric(5,1)", precision: 5, scale: 1, nullable: true),
                actual_hours = table.Column<decimal>(type: "numeric(5,1)", precision: 5, scale: 1, nullable: true),
                status_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                completed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                created_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                archived_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                archived_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                archive_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_tasks", x => x.id);
                table.CheckConstraint("ck_tasks_actual", "actual_hours BETWEEN 0 AND 999.5");
                table.CheckConstraint("ck_tasks_archived", "archived_at_utc IS NULL OR (work_item_id IS NULL AND status IN ('done','cancelled'))");
                table.CheckConstraint("ck_tasks_archived_by", "(archived_at_utc IS NULL) = (archived_by_id IS NULL)");
                table.CheckConstraint("ck_tasks_complexity", "complexity IN ('simple','moderate','complex')");
                table.CheckConstraint("ck_tasks_dates", "due_date IS NULL OR due_date >= start_date");
                table.CheckConstraint("ck_tasks_description", "char_length(description) <= 8000");
                table.CheckConstraint("ck_tasks_done", "(status = 'done') = (completed_at_utc IS NOT NULL)");
                table.CheckConstraint("ck_tasks_estimated", "estimated_hours BETWEEN 0 AND 999.5");
                table.CheckConstraint("ck_tasks_priority", "priority IN ('low','medium','high','urgent')");
                table.CheckConstraint("ck_tasks_reviewer", "reviewer_id IS NULL OR reviewer_id IS DISTINCT FROM assignee_id");
                table.CheckConstraint("ck_tasks_scheduled", "status <> 'scheduled' OR (release_at_utc IS NOT NULL AND released_at_utc IS NULL)");
                table.CheckConstraint("ck_tasks_status", "status IN ('scheduled','todo','in_progress','in_review','done','on_hold','cancelled')");
                table.ForeignKey(
                    name: "fk_tasks_archived_by",
                    column: x => x.archived_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_tasks_assigned_by",
                    column: x => x.assigned_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_tasks_assignee",
                    column: x => x.assignee_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_tasks_created_by",
                    column: x => x.created_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_tasks_parent",
                    column: x => x.parent_id,
                    principalSchema: "lawms",
                    principalTable: "tasks",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_tasks_reviewed_by",
                    column: x => x.reviewed_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_tasks_reviewer",
                    column: x => x.reviewer_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_tasks_series",
                    column: x => x.series_id,
                    principalSchema: "lawms",
                    principalTable: "task_series",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_tasks_type",
                    column: x => x.type_id,
                    principalSchema: "lawms",
                    principalTable: "lookup_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_tasks_work_items",
                    column: x => x.work_item_id,
                    principalSchema: "lawms",
                    principalTable: "work_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "task_activities",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                task_id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                actor_id = table.Column<Guid>(type: "uuid", nullable: true),
                occurred_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                data = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_task_activities", x => x.id);
                table.ForeignKey(
                    name: "fk_task_activities_actor",
                    column: x => x.actor_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_task_activities_tasks",
                    column: x => x.task_id,
                    principalSchema: "lawms",
                    principalTable: "tasks",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "task_attachments",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                task_id = table.Column<Guid>(type: "uuid", nullable: false),
                original_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                extension = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                content_type = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                size_bytes = table.Column<long>(type: "bigint", nullable: false),
                sha256 = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                storage_key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                scan_status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                scan_engine = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                scanned_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                uploaded_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                uploaded_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                removed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                removed_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                removal_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                purged_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_task_attachments", x => x.id);
                table.CheckConstraint("ck_task_attachments_kind", "kind IN ('pdf','word','excel','powerpoint','markdown','text','csv','image')");
                table.CheckConstraint("ck_task_attachments_removed", "(removed_at_utc IS NULL) = (removed_by_id IS NULL)");
                table.CheckConstraint("ck_task_attachments_scan", "scan_status IN ('clean','pending','skipped')");
                table.CheckConstraint("ck_task_attachments_size", "size_bytes > 0");
                table.ForeignKey(
                    name: "fk_task_attachments_removed_by",
                    column: x => x.removed_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_task_attachments_tasks",
                    column: x => x.task_id,
                    principalSchema: "lawms",
                    principalTable: "tasks",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_task_attachments_uploaded_by",
                    column: x => x.uploaded_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "task_checklist_items",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                task_id = table.Column<Guid>(type: "uuid", nullable: false),
                position = table.Column<short>(type: "smallint", nullable: false),
                text = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                is_done = table.Column<bool>(type: "boolean", nullable: false),
                done_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                done_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_task_checklist_items", x => x.id);
                table.CheckConstraint("ck_task_checklist_done", "is_done = (done_at_utc IS NOT NULL)");
                table.ForeignKey(
                    name: "fk_task_checklist_items_done_by",
                    column: x => x.done_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_task_checklist_items_tasks",
                    column: x => x.task_id,
                    principalSchema: "lawms",
                    principalTable: "tasks",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "task_comments",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                task_id = table.Column<Guid>(type: "uuid", nullable: false),
                author_id = table.Column<Guid>(type: "uuid", nullable: false),
                body = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                mentioned_user_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false, defaultValueSql: "'{}'::uuid[]"),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                edited_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                deleted_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_task_comments", x => x.id);
                table.CheckConstraint("ck_task_comments_body", "(deleted_at_utc IS NULL) = (body IS NOT NULL)");
                table.ForeignKey(
                    name: "fk_task_comments_author",
                    column: x => x.author_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_task_comments_tasks",
                    column: x => x.task_id,
                    principalSchema: "lawms",
                    principalTable: "tasks",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "task_deadline_notices",
            schema: "lawms",
            columns: table => new
            {
                task_id = table.Column<Guid>(type: "uuid", nullable: false),
                step = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                due_date = table.Column<DateOnly>(type: "date", nullable: false),
                sent_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_task_deadline_notices", x => new { x.task_id, x.step, x.due_date });
                table.CheckConstraint("ck_task_deadline_notices_step", "step IN ('due_soon','overdue')");
                table.ForeignKey(
                    name: "fk_task_deadline_notices_tasks",
                    column: x => x.task_id,
                    principalSchema: "lawms",
                    principalTable: "tasks",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "task_participants",
            schema: "lawms",
            columns: table => new
            {
                task_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                added_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                added_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_task_participants", x => new { x.task_id, x.user_id });
                table.ForeignKey(
                    name: "fk_task_participants_added_by",
                    column: x => x.added_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_task_participants_tasks",
                    column: x => x.task_id,
                    principalSchema: "lawms",
                    principalTable: "tasks",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_task_participants_users",
                    column: x => x.user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "task_reviewers",
            schema: "lawms",
            columns: table => new
            {
                task_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                added_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_task_reviewers", x => new { x.task_id, x.user_id });
                table.CheckConstraint("ck_task_reviewers_source", "source IN ('item_supervisor','chosen')");
                table.ForeignKey(
                    name: "fk_task_reviewers_tasks",
                    column: x => x.task_id,
                    principalSchema: "lawms",
                    principalTable: "tasks",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_task_reviewers_users",
                    column: x => x.user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "task_updates",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                task_id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                body = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                author_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_task_updates", x => x.id);
                table.CheckConstraint("ck_task_updates_kind", "kind IN ('update','obstacle','delay')");
                table.ForeignKey(
                    name: "fk_task_updates_author",
                    column: x => x.author_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_task_updates_tasks",
                    column: x => x.task_id,
                    principalSchema: "lawms",
                    principalTable: "tasks",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_calendar_event_people_user",
            schema: "lawms",
            table: "calendar_event_people",
            columns: new[] { "user_id", "event_id" });

        migrationBuilder.CreateIndex(
            name: "ix_calendar_events_creator",
            schema: "lawms",
            table: "calendar_events",
            column: "created_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_calendar_events_date",
            schema: "lawms",
            table: "calendar_events",
            column: "event_date",
            filter: "frequency IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_calendar_events_item",
            schema: "lawms",
            table: "calendar_events",
            column: "work_item_id",
            filter: "work_item_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_calendar_events_recurring",
            schema: "lawms",
            table: "calendar_events",
            columns: new[] { "event_date", "repeat_until" },
            filter: "frequency IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_calendar_events_verifier",
            schema: "lawms",
            table: "calendar_events",
            column: "verifier_id",
            filter: "verifier_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_task_activities_actor",
            schema: "lawms",
            table: "task_activities",
            column: "actor_id");

        migrationBuilder.CreateIndex(
            name: "ix_task_activities_task",
            schema: "lawms",
            table: "task_activities",
            columns: new[] { "task_id", "occurred_at_utc", "id" },
            descending: new[] { false, true, true });

        migrationBuilder.CreateIndex(
            name: "ix_task_attachments_pending_scan",
            schema: "lawms",
            table: "task_attachments",
            column: "uploaded_at_utc",
            filter: "scan_status = 'pending'");

        migrationBuilder.CreateIndex(
            name: "ix_task_attachments_purge",
            schema: "lawms",
            table: "task_attachments",
            column: "removed_at_utc",
            filter: "removed_at_utc IS NOT NULL AND purged_at_utc IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_task_attachments_removed_by",
            schema: "lawms",
            table: "task_attachments",
            column: "removed_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_task_attachments_task",
            schema: "lawms",
            table: "task_attachments",
            columns: new[] { "task_id", "uploaded_at_utc" },
            descending: new[] { false, true });

        migrationBuilder.CreateIndex(
            name: "ix_task_attachments_uploaded_by",
            schema: "lawms",
            table: "task_attachments",
            column: "uploaded_by_id");

        migrationBuilder.CreateIndex(
            name: "ux_task_attachments_active_hash",
            schema: "lawms",
            table: "task_attachments",
            columns: new[] { "task_id", "sha256" },
            unique: true,
            filter: "removed_at_utc IS NULL");

        migrationBuilder.CreateIndex(
            name: "ux_task_attachments_storage",
            schema: "lawms",
            table: "task_attachments",
            column: "storage_key",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_task_checklist_done_by",
            schema: "lawms",
            table: "task_checklist_items",
            column: "done_by_id",
            filter: "done_by_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_task_checklist_task",
            schema: "lawms",
            table: "task_checklist_items",
            columns: new[] { "task_id", "position" });

        migrationBuilder.CreateIndex(
            name: "ix_task_comments_author",
            schema: "lawms",
            table: "task_comments",
            column: "author_id");

        migrationBuilder.CreateIndex(
            name: "ix_task_comments_task",
            schema: "lawms",
            table: "task_comments",
            columns: new[] { "task_id", "created_at_utc", "id" });

        migrationBuilder.CreateIndex(
            name: "ix_task_participants_added_by",
            schema: "lawms",
            table: "task_participants",
            column: "added_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_task_participants_user",
            schema: "lawms",
            table: "task_participants",
            columns: new[] { "user_id", "task_id" });

        migrationBuilder.CreateIndex(
            name: "ix_task_reviewers_user",
            schema: "lawms",
            table: "task_reviewers",
            columns: new[] { "user_id", "task_id" });

        migrationBuilder.CreateIndex(
            name: "ix_task_series_created_by",
            schema: "lawms",
            table: "task_series",
            column: "created_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_task_series_item",
            schema: "lawms",
            table: "task_series",
            column: "work_item_id",
            filter: "work_item_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_task_series_next",
            schema: "lawms",
            table: "task_series",
            column: "next_due_date",
            filter: "active");

        migrationBuilder.CreateIndex(
            name: "ix_task_settings_updated_by",
            schema: "lawms",
            table: "task_settings",
            column: "updated_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_task_updates_author",
            schema: "lawms",
            table: "task_updates",
            column: "author_id");

        migrationBuilder.CreateIndex(
            name: "ix_task_updates_task",
            schema: "lawms",
            table: "task_updates",
            columns: new[] { "task_id", "created_at_utc", "id" },
            descending: new[] { false, true, true });

        migrationBuilder.CreateIndex(
            name: "ix_tasks_archived_by",
            schema: "lawms",
            table: "tasks",
            column: "archived_by_id",
            filter: "archived_by_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_tasks_assigned_by",
            schema: "lawms",
            table: "tasks",
            column: "assigned_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_tasks_assignee_status_due",
            schema: "lawms",
            table: "tasks",
            columns: new[] { "assignee_id", "status", "due_date" });

        migrationBuilder.CreateIndex(
            name: "ix_tasks_creator",
            schema: "lawms",
            table: "tasks",
            columns: new[] { "created_by_id", "created_at_utc" },
            descending: new[] { false, true });

        migrationBuilder.CreateIndex(
            name: "ix_tasks_done_recent",
            schema: "lawms",
            table: "tasks",
            column: "completed_at_utc",
            descending: new bool[0],
            filter: "status = 'done'");

        migrationBuilder.CreateIndex(
            name: "ix_tasks_item_status",
            schema: "lawms",
            table: "tasks",
            columns: new[] { "work_item_id", "status" });

        migrationBuilder.CreateIndex(
            name: "ix_tasks_open_due",
            schema: "lawms",
            table: "tasks",
            column: "due_date",
            filter: "due_date IS NOT NULL AND status IN ('todo','in_progress','in_review','on_hold')");

        migrationBuilder.CreateIndex(
            name: "ix_tasks_parent",
            schema: "lawms",
            table: "tasks",
            column: "parent_id",
            filter: "parent_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_tasks_release",
            schema: "lawms",
            table: "tasks",
            column: "release_at_utc",
            filter: "status = 'scheduled'");

        migrationBuilder.CreateIndex(
            name: "ix_tasks_reviewed_by",
            schema: "lawms",
            table: "tasks",
            column: "reviewed_by_id",
            filter: "reviewed_by_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_tasks_reviewer",
            schema: "lawms",
            table: "tasks",
            column: "reviewer_id",
            filter: "reviewer_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_tasks_series",
            schema: "lawms",
            table: "tasks",
            column: "series_id",
            filter: "series_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_tasks_type",
            schema: "lawms",
            table: "tasks",
            column: "type_id");

        migrationBuilder.CreateIndex(
            name: "ux_tasks_reference",
            schema: "lawms",
            table: "tasks",
            column: "reference",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ux_tasks_year_number",
            schema: "lawms",
            table: "tasks",
            columns: new[] { "reference_year", "reference_number" },
            unique: true);

        migrationBuilder.Sql(TrigramSql);
        migrationBuilder.Sql("""
            CREATE INDEX ix_tasks_reference_prefix ON lawms.tasks (reference text_pattern_ops);
            CREATE TABLE lawms.task_counters (
                year integer NOT NULL CONSTRAINT pk_task_counters PRIMARY KEY,
                last_value integer NOT NULL CONSTRAINT ck_task_counters_value CHECK (last_value >= 0));
            INSERT INTO lawms.task_settings (id) VALUES (1) ON CONFLICT DO NOTHING;
            UPDATE lawms.role_claims SET display_name = 'View everyone''s tasks',
                   description = 'Allows the user to perform the ' || chr(39) || 'View everyone''s tasks' || chr(39) || ' action.'
             WHERE claim_type = 'permissions' AND claim_value = 'tasks.read_all';
            """);
        migrationBuilder.Sql(GrantNewPermissionsSql);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS lawms.task_counters;
            DELETE FROM lawms.role_claims WHERE claim_type = 'permissions' AND claim_value IN ('tasks.archive', 'tasks.delete');
            DELETE FROM lawms.pending_actions WHERE kind LIKE 'task.%' OR kind LIKE 'calendar.%';
            DELETE FROM lawms.notifications WHERE subject_kind IN ('task', 'calendar_event');
            """);
        migrationBuilder.DropTable(
            name: "calendar_event_people",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "task_activities",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "task_attachments",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "task_checklist_items",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "task_comments",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "task_deadline_notices",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "task_participants",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "task_reviewers",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "task_settings",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "task_updates",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "calendar_events",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "tasks",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "task_series",
            schema: "lawms");
    }

    // Same as AddWorkItems: pg_trgm makes title search fast; without the extension search still works, only slower.
    private const string TrigramSql = """
        DO $$
        BEGIN
            IF EXISTS (SELECT 1 FROM pg_extension WHERE extname = 'pg_trgm') THEN
                EXECUTE 'CREATE INDEX IF NOT EXISTS ix_tasks_title_trgm ON lawms.tasks USING gin (lower(title) gin_trgm_ops)';
            END IF;
        END $$;
        """;

    // Same pattern as AddWorkItems: grant the new defaults to the existing system roles (seeding is create-only) and
    // refresh the stamps of their users. tasks.read_all now also goes to the supervisor role (Q10).
    private const string GrantNewPermissionsSql = """
        WITH grants(role_name, permission, grp, display_name) AS (VALUES
            ('manager', 'tasks.archive',  'tasks', 'Archive and restore standalone tasks'),
            ('manager', 'tasks.delete',   'tasks', 'Permanently delete archived standalone tasks'),
            ('leader',  'tasks.archive',  'tasks', 'Archive and restore standalone tasks'),
            ('leader',  'tasks.read_all', 'tasks', 'View everyone''s tasks')),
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
