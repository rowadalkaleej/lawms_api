using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261223130147_AddCorrespondence : Migration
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
            name: "source_correspondence_id",
            schema: "lawms",
            table: "tasks",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "correspondence",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                reference = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                reference_year = table.Column<int>(type: "integer", nullable: false),
                reference_number = table.Column<int>(type: "integer", nullable: false),
                type = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                direction = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                status = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                subject = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                party = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                party_reference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                letter_date = table.Column<DateOnly>(type: "date", nullable: false),
                summary = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: true),
                responsible_id = table.Column<Guid>(type: "uuid", nullable: false),
                work_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                task_id = table.Column<Guid>(type: "uuid", nullable: true),
                reply_to_id = table.Column<Guid>(type: "uuid", nullable: true),
                reply_required = table.Column<bool>(type: "boolean", nullable: false),
                reply_due_date = table.Column<DateOnly>(type: "date", nullable: true),
                answered_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                approver_id = table.Column<Guid>(type: "uuid", nullable: true),
                submitted_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                submitted_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                approved_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                sent_on = table.Column<DateOnly>(type: "date", nullable: true),
                status_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                closed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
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
                table.PrimaryKey("pk_correspondence", x => x.id);
                table.CheckConstraint("ck_correspondence_approver", "status <> 'in_approval' OR (approver_id IS NOT NULL AND submitted_by_id IS NOT NULL)");
                table.CheckConstraint("ck_correspondence_not_self_approved", "status <> 'in_approval' OR approver_id NOT IN (created_by_id, responsible_id, submitted_by_id)");
                table.CheckConstraint("ck_correspondence_outgoing_approved", "NOT (type = 'outgoing' AND status IN ('approved','sent')) OR approved_at_utc IS NOT NULL");
                table.CheckConstraint("ck_correspondence_reply", "(NOT reply_required AND reply_due_date IS NULL) OR (reply_required AND direction = 'received' AND reply_due_date IS NOT NULL)");
                table.CheckConstraint("ck_correspondence_self", "reply_to_id IS NULL OR reply_to_id <> id");
                table.CheckConstraint("ck_correspondence_sent", "(status = 'sent') = (sent_on IS NOT NULL)");
                table.CheckConstraint("ck_correspondence_status", "(direction = 'received' AND status IN ('registered','in_progress','responded','closed','cancelled')) OR (direction = 'sent' AND status IN ('draft','in_approval','approved','sent','cancelled'))");
                table.CheckConstraint("ck_correspondence_type_direction", "(type = 'incoming' AND direction = 'received') OR (type = 'outgoing' AND direction = 'sent') OR (type = 'internal' AND direction IN ('received','sent'))");
                table.ForeignKey(
                    name: "fk_correspondence_approver",
                    column: x => x.approver_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_correspondence_archived_by",
                    column: x => x.archived_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_correspondence_created_by",
                    column: x => x.created_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_correspondence_reply_to",
                    column: x => x.reply_to_id,
                    principalSchema: "lawms",
                    principalTable: "correspondence",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_correspondence_responsible",
                    column: x => x.responsible_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_correspondence_submitted_by",
                    column: x => x.submitted_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_correspondence_tasks",
                    column: x => x.task_id,
                    principalSchema: "lawms",
                    principalTable: "tasks",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_correspondence_work_items",
                    column: x => x.work_item_id,
                    principalSchema: "lawms",
                    principalTable: "work_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "correspondence_activities",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                correspondence_id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                actor_id = table.Column<Guid>(type: "uuid", nullable: true),
                occurred_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                data = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_correspondence_activities", x => x.id);
                table.ForeignKey(
                    name: "fk_correspondence_activities_actor",
                    column: x => x.actor_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_correspondence_activities_correspondence",
                    column: x => x.correspondence_id,
                    principalSchema: "lawms",
                    principalTable: "correspondence",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "correspondence_attachments",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                correspondence_id = table.Column<Guid>(type: "uuid", nullable: false),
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
                table.PrimaryKey("pk_correspondence_attachments", x => x.id);
                table.CheckConstraint("ck_correspondence_attachments_kind", "kind IN ('pdf','word','excel','powerpoint','markdown','text','csv','image')");
                table.CheckConstraint("ck_correspondence_attachments_removed", "(removed_at_utc IS NULL) = (removed_by_id IS NULL)");
                table.CheckConstraint("ck_correspondence_attachments_scan", "scan_status IN ('clean','pending','skipped')");
                table.CheckConstraint("ck_correspondence_attachments_size", "size_bytes > 0");
                table.ForeignKey(
                    name: "fk_correspondence_attachments_correspondence",
                    column: x => x.correspondence_id,
                    principalSchema: "lawms",
                    principalTable: "correspondence",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_correspondence_attachments_removed_by",
                    column: x => x.removed_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_correspondence_attachments_uploaded_by",
                    column: x => x.uploaded_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "correspondence_deadline_notices",
            schema: "lawms",
            columns: table => new
            {
                correspondence_id = table.Column<Guid>(type: "uuid", nullable: false),
                step = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                due_date = table.Column<DateOnly>(type: "date", nullable: false),
                sent_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_correspondence_deadline_notices", x => new { x.correspondence_id, x.step, x.due_date });
                table.CheckConstraint("ck_correspondence_deadline_notices_step", "step IN ('due_soon','overdue')");
                table.ForeignKey(
                    name: "fk_correspondence_deadline_notices_correspondence",
                    column: x => x.correspondence_id,
                    principalSchema: "lawms",
                    principalTable: "correspondence",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_tasks_source_correspondence",
            schema: "lawms",
            table: "tasks",
            column: "source_correspondence_id",
            filter: "source_correspondence_id IS NOT NULL");

        migrationBuilder.AddCheckConstraint(
            name: "ck_routings_subject_kind",
            schema: "lawms",
            table: "routings",
            sql: "subject_kind IN ('work_item','task','report','correspondence')");

        migrationBuilder.AddCheckConstraint(
            name: "ck_routing_sends_subject_kind",
            schema: "lawms",
            table: "routing_sends",
            sql: "subject_kind IN ('work_item','task','report','correspondence')");

        migrationBuilder.CreateIndex(
            name: "ix_correspondence_approver",
            schema: "lawms",
            table: "correspondence",
            column: "approver_id",
            filter: "approver_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_correspondence_archived_by",
            schema: "lawms",
            table: "correspondence",
            column: "archived_by_id",
            filter: "archived_by_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_correspondence_created_by",
            schema: "lawms",
            table: "correspondence",
            column: "created_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_correspondence_item",
            schema: "lawms",
            table: "correspondence",
            column: "work_item_id",
            filter: "work_item_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_correspondence_list",
            schema: "lawms",
            table: "correspondence",
            columns: new[] { "letter_date", "id" },
            descending: new bool[0],
            filter: "archived_at_utc IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_correspondence_reply_due",
            schema: "lawms",
            table: "correspondence",
            column: "reply_due_date",
            filter: "reply_required AND answered_at_utc IS NULL AND status IN ('registered','in_progress') AND archived_at_utc IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_correspondence_reply_to",
            schema: "lawms",
            table: "correspondence",
            column: "reply_to_id",
            filter: "reply_to_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_correspondence_responsible",
            schema: "lawms",
            table: "correspondence",
            columns: new[] { "responsible_id", "status" },
            filter: "archived_at_utc IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_correspondence_submitted_by",
            schema: "lawms",
            table: "correspondence",
            column: "submitted_by_id",
            filter: "submitted_by_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_correspondence_task",
            schema: "lawms",
            table: "correspondence",
            column: "task_id",
            filter: "task_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ux_correspondence_number",
            schema: "lawms",
            table: "correspondence",
            columns: new[] { "reference_year", "reference_number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ux_correspondence_reference",
            schema: "lawms",
            table: "correspondence",
            column: "reference",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_correspondence_activities_actor",
            schema: "lawms",
            table: "correspondence_activities",
            column: "actor_id");

        migrationBuilder.CreateIndex(
            name: "ix_correspondence_activities_report",
            schema: "lawms",
            table: "correspondence_activities",
            columns: new[] { "correspondence_id", "occurred_at_utc", "id" },
            descending: new[] { false, true, true });

        migrationBuilder.CreateIndex(
            name: "ix_correspondence_attachments_pending_scan",
            schema: "lawms",
            table: "correspondence_attachments",
            column: "uploaded_at_utc",
            filter: "scan_status = 'pending'");

        migrationBuilder.CreateIndex(
            name: "ix_correspondence_attachments_purge",
            schema: "lawms",
            table: "correspondence_attachments",
            column: "removed_at_utc",
            filter: "removed_at_utc IS NOT NULL AND purged_at_utc IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_correspondence_attachments_removed_by",
            schema: "lawms",
            table: "correspondence_attachments",
            column: "removed_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_correspondence_attachments_report",
            schema: "lawms",
            table: "correspondence_attachments",
            columns: new[] { "correspondence_id", "uploaded_at_utc" },
            descending: new[] { false, true });

        migrationBuilder.CreateIndex(
            name: "ix_correspondence_attachments_uploaded_by",
            schema: "lawms",
            table: "correspondence_attachments",
            column: "uploaded_by_id");

        migrationBuilder.CreateIndex(
            name: "ux_correspondence_attachments_active_hash",
            schema: "lawms",
            table: "correspondence_attachments",
            columns: new[] { "correspondence_id", "sha256" },
            unique: true,
            filter: "removed_at_utc IS NULL");

        migrationBuilder.CreateIndex(
            name: "ux_correspondence_attachments_storage",
            schema: "lawms",
            table: "correspondence_attachments",
            column: "storage_key",
            unique: true);

        migrationBuilder.AddForeignKey(
            name: "fk_tasks_source_correspondence",
            schema: "lawms",
            table: "tasks",
            column: "source_correspondence_id",
            principalSchema: "lawms",
            principalTable: "correspondence",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        migrationBuilder.Sql("""
            CREATE TABLE lawms.correspondence_counters (
                year        int PRIMARY KEY,
                last_value  int NOT NULL
            );
            """);
        migrationBuilder.Sql(GrantNewPermissionsSql);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // KPI facts of letter routings go before the routings they point to; the old check constraints come back last.
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS lawms.correspondence_counters;
            DELETE FROM lawms.role_claims WHERE claim_type = 'permissions'
               AND claim_value IN ('correspondence.create', 'correspondence.manage');
            DELETE FROM lawms.pending_actions WHERE kind LIKE 'correspondence.%';
            DELETE FROM lawms.pending_actions WHERE kind = 'routing.act'
               AND subject_id IN (SELECT id::text FROM lawms.routings WHERE subject_kind = 'correspondence');
            DELETE FROM lawms.notifications WHERE subject_kind = 'correspondence';
            DELETE FROM lawms.notifications WHERE subject_kind = 'routing'
               AND subject_id IN (SELECT id::text FROM lawms.routings WHERE subject_kind = 'correspondence');
            DELETE FROM lawms.kpi_facts WHERE subject_kind = 'routing'
               AND subject_id IN (SELECT id FROM lawms.routings WHERE subject_kind = 'correspondence');
            DELETE FROM lawms.routings WHERE subject_kind = 'correspondence';
            DELETE FROM lawms.routing_sends WHERE subject_kind = 'correspondence';
            """);

        migrationBuilder.DropForeignKey(
            name: "fk_tasks_source_correspondence",
            schema: "lawms",
            table: "tasks");

        migrationBuilder.DropTable(
            name: "correspondence_activities",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "correspondence_attachments",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "correspondence_deadline_notices",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "correspondence",
            schema: "lawms");

        migrationBuilder.DropIndex(
            name: "ix_tasks_source_correspondence",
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
            name: "source_correspondence_id",
            schema: "lawms",
            table: "tasks");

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
    }

    /// <summary>Same as AddReports: existing system roles get the new permissions once, and their users a fresh security stamp.</summary>
    private const string GrantNewPermissionsSql = """
        WITH grants(role_name, permission, grp, display_name) AS (VALUES
            ('manager',  'correspondence.create', 'correspondence', 'Register correspondence'),
            ('manager',  'correspondence.manage', 'correspondence', 'Manage any correspondence'),
            ('leader',   'correspondence.create', 'correspondence', 'Register correspondence'),
            ('leader',   'correspondence.manage', 'correspondence', 'Manage any correspondence'),
            ('employee', 'correspondence.create', 'correspondence', 'Register correspondence')),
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
