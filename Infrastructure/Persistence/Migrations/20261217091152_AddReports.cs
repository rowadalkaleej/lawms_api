using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261217091152_AddReports : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_routings_subject_kind",
            schema: "lawms",
            table: "routings");

        migrationBuilder.DropCheckConstraint(
            name: "ck_routing_sends_subject_kind",
            schema: "lawms",
            table: "routing_sends");

        migrationBuilder.AddColumn<Guid>(
            name: "source_recommendation_id",
            schema: "lawms",
            table: "tasks",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "source_report_id",
            schema: "lawms",
            table: "tasks",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "report_settings",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false),
                decision_days = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)3),
                due_soon_days = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)3),
                max_attachments_per_report = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)30),
                updated_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_report_settings", x => x.id);
                table.CheckConstraint("ck_report_settings_attachments", "max_attachments_per_report BETWEEN 1 AND 100");
                table.CheckConstraint("ck_report_settings_decision", "decision_days BETWEEN 1 AND 30");
                table.CheckConstraint("ck_report_settings_due_soon", "due_soon_days BETWEEN 1 AND 30");
                table.CheckConstraint("ck_report_settings_singleton", "id = 1");
                table.ForeignKey(
                    name: "fk_report_settings_updated_by",
                    column: x => x.updated_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "report_templates",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name_en = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                name_ar = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                description = table.Column<string>(type: "text", nullable: true),
                report_type_id = table.Column<Guid>(type: "uuid", nullable: false),
                required_attachments = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'::text[]"),
                is_active = table.Column<bool>(type: "boolean", nullable: false),
                template_version = table.Column<int>(type: "integer", nullable: false),
                created_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                updated_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_report_templates", x => x.id);
                table.CheckConstraint("ck_report_templates_attachments", "cardinality(required_attachments) <= 10");
                table.CheckConstraint("ck_report_templates_description", "char_length(description) <= 1000");
                table.ForeignKey(
                    name: "fk_report_templates_created_by",
                    column: x => x.created_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_report_templates_type",
                    column: x => x.report_type_id,
                    principalSchema: "lawms",
                    principalTable: "lookup_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_report_templates_updated_by",
                    column: x => x.updated_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "report_template_sections",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                template_id = table.Column<Guid>(type: "uuid", nullable: false),
                position = table.Column<short>(type: "smallint", nullable: false),
                key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                title_en = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                title_ar = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                is_required = table.Column<bool>(type: "boolean", nullable: false),
                guidance = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                default_text = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_report_template_sections", x => x.id);
                table.CheckConstraint("ck_report_template_sections_default", "char_length(default_text) <= 20000");
                table.CheckConstraint("ck_report_template_sections_kind", "kind IN ('text','recommendations')");
                table.ForeignKey(
                    name: "fk_report_template_sections_templates",
                    column: x => x.template_id,
                    principalSchema: "lawms",
                    principalTable: "report_templates",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "report_template_steps",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                template_id = table.Column<Guid>(type: "uuid", nullable: false),
                position = table.Column<short>(type: "smallint", nullable: false),
                name_en = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                name_ar = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                role_id = table.Column<Guid>(type: "uuid", nullable: true),
                user_id = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_report_template_steps", x => x.id);
                table.CheckConstraint("ck_report_template_steps_position", "position BETWEEN 1 AND 3");
                table.CheckConstraint("ck_report_template_steps_who", "(role_id IS NULL) <> (user_id IS NULL)");
                table.ForeignKey(
                    name: "fk_report_template_steps_role",
                    column: x => x.role_id,
                    principalSchema: "lawms",
                    principalTable: "roles",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_report_template_steps_templates",
                    column: x => x.template_id,
                    principalSchema: "lawms",
                    principalTable: "report_templates",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_report_template_steps_user",
                    column: x => x.user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "reports",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                reference = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                reference_year = table.Column<int>(type: "integer", nullable: false),
                reference_number = table.Column<int>(type: "integer", nullable: false),
                title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                addressed_to = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                report_type_id = table.Column<Guid>(type: "uuid", nullable: false),
                template_id = table.Column<Guid>(type: "uuid", nullable: true),
                template_version = table.Column<int>(type: "integer", nullable: true),
                work_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                task_id = table.Column<Guid>(type: "uuid", nullable: true),
                author_id = table.Column<Guid>(type: "uuid", nullable: false),
                level = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                effective_level = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                status = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                version_number = table.Column<int>(type: "integer", nullable: false),
                round = table.Column<short>(type: "smallint", nullable: false),
                returns_count = table.Column<short>(type: "smallint", nullable: false),
                current_step = table.Column<short>(type: "smallint", nullable: true),
                approved_version = table.Column<int>(type: "integer", nullable: true),
                due_date = table.Column<DateOnly>(type: "date", nullable: true),
                issued_on = table.Column<DateOnly>(type: "date", nullable: true),
                issued_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                status_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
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
                table.PrimaryKey("pk_reports", x => x.id);
                table.CheckConstraint("ck_reports_archived", "archived_at_utc IS NULL OR status IN ('issued','cancelled')");
                table.CheckConstraint("ck_reports_archived_by", "(archived_at_utc IS NULL) = (archived_by_id IS NULL)");
                table.CheckConstraint("ck_reports_effective_level", "effective_level IN ('internal','confidential','restricted')");
                table.CheckConstraint("ck_reports_issued", "(status = 'issued') = (issued_on IS NOT NULL) OR status IN ('draft','in_approval')");
                table.CheckConstraint("ck_reports_level", "level IN ('internal','confidential','restricted')");
                table.CheckConstraint("ck_reports_status", "status IN ('draft','in_approval','approved','issued','cancelled')");
                table.CheckConstraint("ck_reports_step", "(status = 'in_approval') = (current_step IS NOT NULL)");
                table.ForeignKey(
                    name: "fk_reports_archived_by",
                    column: x => x.archived_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_reports_author",
                    column: x => x.author_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_reports_created_by",
                    column: x => x.created_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_reports_issued_by",
                    column: x => x.issued_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_reports_tasks",
                    column: x => x.task_id,
                    principalSchema: "lawms",
                    principalTable: "tasks",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_reports_template",
                    column: x => x.template_id,
                    principalSchema: "lawms",
                    principalTable: "report_templates",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_reports_type",
                    column: x => x.report_type_id,
                    principalSchema: "lawms",
                    principalTable: "lookup_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_reports_work_items",
                    column: x => x.work_item_id,
                    principalSchema: "lawms",
                    principalTable: "work_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "report_activities",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                report_id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                actor_id = table.Column<Guid>(type: "uuid", nullable: true),
                occurred_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                data = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_report_activities", x => x.id);
                table.ForeignKey(
                    name: "fk_report_activities_actor",
                    column: x => x.actor_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_report_activities_reports",
                    column: x => x.report_id,
                    principalSchema: "lawms",
                    principalTable: "reports",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "report_approval_history",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                report_id = table.Column<Guid>(type: "uuid", nullable: false),
                version_number = table.Column<int>(type: "integer", nullable: false),
                position = table.Column<short>(type: "smallint", nullable: true),
                action = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                actor_id = table.Column<Guid>(type: "uuid", nullable: false),
                approver_id = table.Column<Guid>(type: "uuid", nullable: true),
                note = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                occurred_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_report_approval_history", x => x.id);
                table.CheckConstraint("ck_report_approval_history_action", "action IN ('submitted','approved','returned','recalled','approver_changed','finalised')");
                table.ForeignKey(
                    name: "fk_report_approval_history_actor",
                    column: x => x.actor_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_report_approval_history_approver",
                    column: x => x.approver_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_report_approval_history_reports",
                    column: x => x.report_id,
                    principalSchema: "lawms",
                    principalTable: "reports",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "report_approval_steps",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                report_id = table.Column<Guid>(type: "uuid", nullable: false),
                position = table.Column<short>(type: "smallint", nullable: false),
                name_en = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                name_ar = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                role_id = table.Column<Guid>(type: "uuid", nullable: true),
                user_id = table.Column<Guid>(type: "uuid", nullable: true),
                approver_id = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_report_approval_steps", x => x.id);
                table.CheckConstraint("ck_report_approval_steps_who", "(role_id IS NULL) <> (user_id IS NULL)");
                table.ForeignKey(
                    name: "fk_report_approval_steps_approver",
                    column: x => x.approver_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_report_approval_steps_reports",
                    column: x => x.report_id,
                    principalSchema: "lawms",
                    principalTable: "reports",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_report_approval_steps_role",
                    column: x => x.role_id,
                    principalSchema: "lawms",
                    principalTable: "roles",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_report_approval_steps_user",
                    column: x => x.user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "report_attachments",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                report_id = table.Column<Guid>(type: "uuid", nullable: false),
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
                table.PrimaryKey("pk_report_attachments", x => x.id);
                table.CheckConstraint("ck_report_attachments_kind", "kind IN ('pdf','word','excel','powerpoint','markdown','text','csv','image')");
                table.CheckConstraint("ck_report_attachments_removed", "(removed_at_utc IS NULL) = (removed_by_id IS NULL)");
                table.CheckConstraint("ck_report_attachments_scan", "scan_status IN ('clean','pending','skipped')");
                table.CheckConstraint("ck_report_attachments_size", "size_bytes > 0");
                table.ForeignKey(
                    name: "fk_report_attachments_removed_by",
                    column: x => x.removed_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_report_attachments_reports",
                    column: x => x.report_id,
                    principalSchema: "lawms",
                    principalTable: "reports",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_report_attachments_uploaded_by",
                    column: x => x.uploaded_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "report_comments",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                report_id = table.Column<Guid>(type: "uuid", nullable: false),
                author_id = table.Column<Guid>(type: "uuid", nullable: false),
                body = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                mentioned_user_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false, defaultValueSql: "'{}'::uuid[]"),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                edited_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                deleted_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_report_comments", x => x.id);
                table.CheckConstraint("ck_report_comments_body", "(deleted_at_utc IS NULL) = (body IS NOT NULL)");
                table.ForeignKey(
                    name: "fk_report_comments_author",
                    column: x => x.author_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_report_comments_reports",
                    column: x => x.report_id,
                    principalSchema: "lawms",
                    principalTable: "reports",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "report_deadline_notices",
            schema: "lawms",
            columns: table => new
            {
                report_id = table.Column<Guid>(type: "uuid", nullable: false),
                step = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                due_date = table.Column<DateOnly>(type: "date", nullable: false),
                sent_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_report_deadline_notices", x => new { x.report_id, x.step, x.due_date });
                table.CheckConstraint("ck_report_deadline_notices_step", "step IN ('due_soon','overdue')");
                table.ForeignKey(
                    name: "fk_report_deadline_notices_reports",
                    column: x => x.report_id,
                    principalSchema: "lawms",
                    principalTable: "reports",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "report_people",
            schema: "lawms",
            columns: table => new
            {
                report_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                role = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                added_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                added_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_report_people", x => new { x.report_id, x.user_id });
                table.CheckConstraint("ck_report_people_role", "role IN ('author','contributor','reader')");
                table.ForeignKey(
                    name: "fk_report_people_added_by",
                    column: x => x.added_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_report_people_reports",
                    column: x => x.report_id,
                    principalSchema: "lawms",
                    principalTable: "reports",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_report_people_users",
                    column: x => x.user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "report_recommendations",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                report_id = table.Column<Guid>(type: "uuid", nullable: false),
                position = table.Column<short>(type: "smallint", nullable: true),
                text = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                first_version = table.Column<int>(type: "integer", nullable: false),
                last_version = table.Column<int>(type: "integer", nullable: true),
                follow_up_task_id = table.Column<Guid>(type: "uuid", nullable: true),
                follow_up_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                follow_up_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_report_recommendations", x => x.id);
                table.CheckConstraint("ck_report_recommendations_follow_up", "(follow_up_task_id IS NULL) OR (follow_up_by_id IS NOT NULL AND follow_up_at_utc IS NOT NULL)");
                table.ForeignKey(
                    name: "fk_report_recommendations_follow_up_by",
                    column: x => x.follow_up_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_report_recommendations_reports",
                    column: x => x.report_id,
                    principalSchema: "lawms",
                    principalTable: "reports",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_report_recommendations_task",
                    column: x => x.follow_up_task_id,
                    principalSchema: "lawms",
                    principalTable: "tasks",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "report_sections",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                report_id = table.Column<Guid>(type: "uuid", nullable: false),
                position = table.Column<short>(type: "smallint", nullable: false),
                key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                title_en = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                title_ar = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                is_required = table.Column<bool>(type: "boolean", nullable: false),
                guidance = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                body = table.Column<string>(type: "text", nullable: true),
                updated_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_report_sections", x => x.id);
                table.CheckConstraint("ck_report_sections_body", "body IS NULL OR char_length(body) <= 50000");
                table.CheckConstraint("ck_report_sections_kind", "kind IN ('text','recommendations')");
                table.ForeignKey(
                    name: "fk_report_sections_reports",
                    column: x => x.report_id,
                    principalSchema: "lawms",
                    principalTable: "reports",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_report_sections_updated_by",
                    column: x => x.updated_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "report_versions",
            schema: "lawms",
            columns: table => new
            {
                report_id = table.Column<Guid>(type: "uuid", nullable: false),
                version_number = table.Column<int>(type: "integer", nullable: false),
                status = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                snapshot = table.Column<string>(type: "jsonb", nullable: false),
                revision_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                rounds = table.Column<short>(type: "smallint", nullable: false),
                returns = table.Column<short>(type: "smallint", nullable: false),
                submitted_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                submitted_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                approved_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                approved_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                issued_on = table.Column<DateOnly>(type: "date", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_report_versions", x => new { x.report_id, x.version_number });
                table.CheckConstraint("ck_report_versions_status", "status IN ('submitted','approved','superseded','discarded')");
                table.ForeignKey(
                    name: "fk_report_versions_approved_by",
                    column: x => x.approved_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_report_versions_reports",
                    column: x => x.report_id,
                    principalSchema: "lawms",
                    principalTable: "reports",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_report_versions_submitted_by",
                    column: x => x.submitted_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "ix_tasks_source_recommendation",
            schema: "lawms",
            table: "tasks",
            column: "source_recommendation_id",
            filter: "source_recommendation_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_tasks_source_report",
            schema: "lawms",
            table: "tasks",
            column: "source_report_id",
            filter: "source_report_id IS NOT NULL");

        migrationBuilder.AddCheckConstraint(
            name: "ck_routings_subject_kind",
            schema: "lawms",
            table: "routings",
            sql: "subject_kind IN ('work_item','task','report')");

        migrationBuilder.AddCheckConstraint(
            name: "ck_routing_sends_subject_kind",
            schema: "lawms",
            table: "routing_sends",
            sql: "subject_kind IN ('work_item','task','report')");

        migrationBuilder.CreateIndex(
            name: "ix_report_activities_actor",
            schema: "lawms",
            table: "report_activities",
            column: "actor_id");

        migrationBuilder.CreateIndex(
            name: "ix_report_activities_report",
            schema: "lawms",
            table: "report_activities",
            columns: new[] { "report_id", "occurred_at_utc", "id" },
            descending: new[] { false, true, true });

        migrationBuilder.CreateIndex(
            name: "ix_report_approval_history_actor",
            schema: "lawms",
            table: "report_approval_history",
            column: "actor_id");

        migrationBuilder.CreateIndex(
            name: "ix_report_approval_history_approver",
            schema: "lawms",
            table: "report_approval_history",
            column: "approver_id",
            filter: "approver_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_report_approval_history_report",
            schema: "lawms",
            table: "report_approval_history",
            columns: new[] { "report_id", "occurred_at_utc" });

        migrationBuilder.CreateIndex(
            name: "ix_report_approval_steps_approver",
            schema: "lawms",
            table: "report_approval_steps",
            column: "approver_id",
            filter: "approver_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_report_approval_steps_role",
            schema: "lawms",
            table: "report_approval_steps",
            column: "role_id",
            filter: "role_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_report_approval_steps_user",
            schema: "lawms",
            table: "report_approval_steps",
            column: "user_id",
            filter: "user_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ux_report_approval_steps_position",
            schema: "lawms",
            table: "report_approval_steps",
            columns: new[] { "report_id", "position" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_report_attachments_pending_scan",
            schema: "lawms",
            table: "report_attachments",
            column: "uploaded_at_utc",
            filter: "scan_status = 'pending'");

        migrationBuilder.CreateIndex(
            name: "ix_report_attachments_purge",
            schema: "lawms",
            table: "report_attachments",
            column: "removed_at_utc",
            filter: "removed_at_utc IS NOT NULL AND purged_at_utc IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_report_attachments_removed_by",
            schema: "lawms",
            table: "report_attachments",
            column: "removed_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_report_attachments_report",
            schema: "lawms",
            table: "report_attachments",
            columns: new[] { "report_id", "uploaded_at_utc" },
            descending: new[] { false, true });

        migrationBuilder.CreateIndex(
            name: "ix_report_attachments_uploaded_by",
            schema: "lawms",
            table: "report_attachments",
            column: "uploaded_by_id");

        migrationBuilder.CreateIndex(
            name: "ux_report_attachments_active_hash",
            schema: "lawms",
            table: "report_attachments",
            columns: new[] { "report_id", "sha256" },
            unique: true,
            filter: "removed_at_utc IS NULL");

        migrationBuilder.CreateIndex(
            name: "ux_report_attachments_storage",
            schema: "lawms",
            table: "report_attachments",
            column: "storage_key",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_report_comments_author",
            schema: "lawms",
            table: "report_comments",
            column: "author_id");

        migrationBuilder.CreateIndex(
            name: "ix_report_comments_report",
            schema: "lawms",
            table: "report_comments",
            columns: new[] { "report_id", "created_at_utc", "id" });

        migrationBuilder.CreateIndex(
            name: "ix_report_people_added_by",
            schema: "lawms",
            table: "report_people",
            column: "added_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_report_people_user",
            schema: "lawms",
            table: "report_people",
            columns: new[] { "user_id", "report_id" });

        migrationBuilder.CreateIndex(
            name: "ix_report_recommendations_follow_up_by",
            schema: "lawms",
            table: "report_recommendations",
            column: "follow_up_by_id",
            filter: "follow_up_by_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_report_recommendations_report",
            schema: "lawms",
            table: "report_recommendations",
            columns: new[] { "report_id", "position" });

        migrationBuilder.CreateIndex(
            name: "ux_report_recommendations_task",
            schema: "lawms",
            table: "report_recommendations",
            column: "follow_up_task_id",
            unique: true,
            filter: "follow_up_task_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_report_sections_updated_by",
            schema: "lawms",
            table: "report_sections",
            column: "updated_by_id",
            filter: "updated_by_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ux_report_sections_key",
            schema: "lawms",
            table: "report_sections",
            columns: new[] { "report_id", "key" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_report_settings_updated_by",
            schema: "lawms",
            table: "report_settings",
            column: "updated_by_id");

        migrationBuilder.CreateIndex(
            name: "ux_report_template_sections_key",
            schema: "lawms",
            table: "report_template_sections",
            columns: new[] { "template_id", "key" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ux_report_template_sections_one_recs",
            schema: "lawms",
            table: "report_template_sections",
            column: "template_id",
            unique: true,
            filter: "kind = 'recommendations'");

        migrationBuilder.CreateIndex(
            name: "ux_report_template_sections_position",
            schema: "lawms",
            table: "report_template_sections",
            columns: new[] { "template_id", "position" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_report_template_steps_role",
            schema: "lawms",
            table: "report_template_steps",
            column: "role_id",
            filter: "role_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_report_template_steps_user",
            schema: "lawms",
            table: "report_template_steps",
            column: "user_id",
            filter: "user_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ux_report_template_steps_position",
            schema: "lawms",
            table: "report_template_steps",
            columns: new[] { "template_id", "position" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_report_templates_created_by",
            schema: "lawms",
            table: "report_templates",
            column: "created_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_report_templates_type",
            schema: "lawms",
            table: "report_templates",
            column: "report_type_id");

        migrationBuilder.CreateIndex(
            name: "ix_report_templates_updated_by",
            schema: "lawms",
            table: "report_templates",
            column: "updated_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_report_versions_approved_by",
            schema: "lawms",
            table: "report_versions",
            column: "approved_by_id",
            filter: "approved_by_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_report_versions_submitted_by",
            schema: "lawms",
            table: "report_versions",
            column: "submitted_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_reports_archived_by",
            schema: "lawms",
            table: "reports",
            column: "archived_by_id",
            filter: "archived_by_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_reports_author_status",
            schema: "lawms",
            table: "reports",
            columns: new[] { "author_id", "status" },
            filter: "archived_at_utc IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_reports_created_by",
            schema: "lawms",
            table: "reports",
            column: "created_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_reports_effective_level",
            schema: "lawms",
            table: "reports",
            columns: new[] { "effective_level", "id" },
            filter: "effective_level <> 'internal'");

        migrationBuilder.CreateIndex(
            name: "ix_reports_issued_by",
            schema: "lawms",
            table: "reports",
            column: "issued_by_id",
            filter: "issued_by_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_reports_item",
            schema: "lawms",
            table: "reports",
            column: "work_item_id",
            filter: "work_item_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_reports_open_due",
            schema: "lawms",
            table: "reports",
            column: "due_date",
            filter: "due_date IS NOT NULL AND status IN ('draft','in_approval')");

        migrationBuilder.CreateIndex(
            name: "ix_reports_status_created",
            schema: "lawms",
            table: "reports",
            columns: new[] { "status", "created_at_utc" },
            descending: new[] { false, true },
            filter: "archived_at_utc IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_reports_task",
            schema: "lawms",
            table: "reports",
            column: "task_id",
            filter: "task_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_reports_template",
            schema: "lawms",
            table: "reports",
            column: "template_id",
            filter: "template_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_reports_type",
            schema: "lawms",
            table: "reports",
            column: "report_type_id");

        migrationBuilder.CreateIndex(
            name: "ux_reports_reference",
            schema: "lawms",
            table: "reports",
            column: "reference",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ux_reports_year_number",
            schema: "lawms",
            table: "reports",
            columns: new[] { "reference_year", "reference_number" },
            unique: true);

        migrationBuilder.AddForeignKey(
            name: "fk_tasks_source_recommendation",
            schema: "lawms",
            table: "tasks",
            column: "source_recommendation_id",
            principalSchema: "lawms",
            principalTable: "report_recommendations",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        migrationBuilder.AddForeignKey(
            name: "fk_tasks_source_report",
            schema: "lawms",
            table: "tasks",
            column: "source_report_id",
            principalSchema: "lawms",
            principalTable: "reports",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        migrationBuilder.Sql(TrigramSql);
        migrationBuilder.Sql("""
            CREATE INDEX ix_reports_reference_prefix ON lawms.reports (reference text_pattern_ops);
            CREATE UNIQUE INDEX ux_report_templates_name_en ON lawms.report_templates (lower(name_en)) WHERE is_active;
            CREATE UNIQUE INDEX ux_report_templates_name_ar ON lawms.report_templates (name_ar) WHERE is_active;
            CREATE TABLE lawms.report_counters (
                year integer NOT NULL CONSTRAINT pk_report_counters PRIMARY KEY,
                last_value integer NOT NULL CONSTRAINT ck_report_counters_value CHECK (last_value >= 0));
            INSERT INTO lawms.report_settings (id) VALUES (1) ON CONFLICT DO NOTHING;

            -- Q18 / V3: an approved version can never change, in code or in the database.
            CREATE FUNCTION lawms.report_versions_lock() RETURNS trigger LANGUAGE plpgsql AS $fn$
            BEGIN
              IF OLD.approved_at_utc IS NOT NULL AND NEW.snapshot IS DISTINCT FROM OLD.snapshot THEN
                RAISE EXCEPTION 'approved report version is immutable' USING ERRCODE = 'check_violation';
              END IF;
              RETURN NEW;
            END $fn$;
            CREATE TRIGGER trg_report_versions_lock BEFORE UPDATE ON lawms.report_versions
              FOR EACH ROW EXECUTE FUNCTION lawms.report_versions_lock();
            """);
        migrationBuilder.Sql(GrantNewPermissionsSql);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER IF EXISTS trg_report_versions_lock ON lawms.report_versions;
            DROP FUNCTION IF EXISTS lawms.report_versions_lock();
            DROP TABLE IF EXISTS lawms.report_counters;
            DELETE FROM lawms.role_claims WHERE claim_type = 'permissions'
               AND claim_value IN ('reports.create', 'reports.manage', 'reports.archive', 'reports.delete');
            DELETE FROM lawms.pending_actions WHERE kind LIKE 'report.%';
            DELETE FROM lawms.notifications WHERE subject_kind = 'report';
            DELETE FROM lawms.routing_sends WHERE subject_kind = 'report';
            DELETE FROM lawms.routings WHERE subject_kind = 'report';
            DELETE FROM lawms.kpi_facts WHERE subject_kind = 'report';
            """);
        migrationBuilder.DropForeignKey(
            name: "fk_tasks_source_recommendation",
            schema: "lawms",
            table: "tasks");

        migrationBuilder.DropForeignKey(
            name: "fk_tasks_source_report",
            schema: "lawms",
            table: "tasks");

        migrationBuilder.DropTable(
            name: "report_activities",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "report_approval_history",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "report_approval_steps",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "report_attachments",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "report_comments",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "report_deadline_notices",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "report_people",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "report_recommendations",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "report_sections",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "report_settings",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "report_template_sections",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "report_template_steps",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "report_versions",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "reports",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "report_templates",
            schema: "lawms");

        migrationBuilder.DropIndex(
            name: "ix_tasks_source_recommendation",
            schema: "lawms",
            table: "tasks");

        migrationBuilder.DropIndex(
            name: "ix_tasks_source_report",
            schema: "lawms",
            table: "tasks");

        migrationBuilder.DropCheckConstraint(
            name: "ck_routings_subject_kind",
            schema: "lawms",
            table: "routings");

        migrationBuilder.DropCheckConstraint(
            name: "ck_routing_sends_subject_kind",
            schema: "lawms",
            table: "routing_sends");

        migrationBuilder.DropColumn(
            name: "source_recommendation_id",
            schema: "lawms",
            table: "tasks");

        migrationBuilder.DropColumn(
            name: "source_report_id",
            schema: "lawms",
            table: "tasks");

        migrationBuilder.AddCheckConstraint(
            name: "ck_routings_subject_kind",
            schema: "lawms",
            table: "routings",
            sql: "subject_kind IN ('work_item','task')");

        migrationBuilder.AddCheckConstraint(
            name: "ck_routing_sends_subject_kind",
            schema: "lawms",
            table: "routing_sends",
            sql: "subject_kind IN ('work_item','task')");
    }

    private const string TrigramSql = """
        DO $$
        BEGIN
            IF EXISTS (SELECT 1 FROM pg_extension WHERE extname = 'pg_trgm') THEN
                EXECUTE 'CREATE INDEX IF NOT EXISTS ix_reports_title_trgm ON lawms.reports USING gin (lower(title) gin_trgm_ops)';
            END IF;
        END $$;
        """;

    // Same pattern as AddTasksAndCalendar: roles are create-only (F01 Q9), so grant the new defaults (03-design §1) to the
    // existing system roles and refresh the stamps of their users.
    private const string GrantNewPermissionsSql = """
        WITH grants(role_name, permission, grp, display_name) AS (VALUES
            ('manager',  'reports.create',  'reports', 'Create reports'),
            ('manager',  'reports.manage',  'reports', 'Manage any report'),
            ('manager',  'reports.archive', 'reports', 'Archive reports'),
            ('manager',  'reports.delete',  'reports', 'Delete archived reports'),
            ('leader',   'reports.create',  'reports', 'Create reports'),
            ('leader',   'reports.manage',  'reports', 'Manage any report'),
            ('leader',   'reports.archive', 'reports', 'Archive reports'),
            ('employee', 'reports.create',  'reports', 'Create reports')),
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
