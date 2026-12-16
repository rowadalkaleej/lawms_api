using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Persistence.Migrations;

/// <inheritdoc />
/// <summary>Feature 07 inbox and routing (04-schema): routings, routing_sends, inbox_settings, routing_counters.</summary>
public partial class _20261215220237_AddInboxAndRouting : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "inbox_settings",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false),
                default_response_working_days = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)0),
                max_recipients = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)20),
                allow_forward = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                completed_tab_days = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)90),
                updated_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_inbox_settings", x => x.id);
                table.CheckConstraint("ck_inbox_settings_completed_days", "completed_tab_days BETWEEN 7 AND 365");
                table.CheckConstraint("ck_inbox_settings_default_days", "default_response_working_days BETWEEN 0 AND 30");
                table.CheckConstraint("ck_inbox_settings_max_recipients", "max_recipients BETWEEN 1 AND 50");
                table.CheckConstraint("ck_inbox_settings_singleton", "id = 1");
                table.ForeignKey(
                    name: "fk_inbox_settings_updated_by",
                    column: x => x.updated_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "routing_sends",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                subject_kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                subject_id = table.Column<Guid>(type: "uuid", nullable: false),
                work_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                purpose = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                from_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                recipient_count = table.Column<short>(type: "smallint", nullable: false),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_routing_sends", x => x.id);
                table.CheckConstraint("ck_routing_sends_count", "recipient_count BETWEEN 1 AND 50");
                table.CheckConstraint("ck_routing_sends_purpose", "purpose IN ('action','response','coordination','information','delegation','transfer')");
                table.CheckConstraint("ck_routing_sends_subject_kind", "subject_kind IN ('work_item','task')");
                table.ForeignKey(
                    name: "fk_routing_sends_from",
                    column: x => x.from_user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_routing_sends_work_items",
                    column: x => x.work_item_id,
                    principalSchema: "lawms",
                    principalTable: "work_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "routings",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                reference = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                reference_year = table.Column<int>(type: "integer", nullable: false),
                reference_number = table.Column<int>(type: "integer", nullable: false),
                send_id = table.Column<Guid>(type: "uuid", nullable: false),
                subject_kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                subject_id = table.Column<Guid>(type: "uuid", nullable: false),
                work_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                purpose = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                from_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                to_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                parent_id = table.Column<Guid>(type: "uuid", nullable: true),
                resent_from_id = table.Column<Guid>(type: "uuid", nullable: true),
                chain_depth = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)0),
                instructions = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                priority = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                due_date = table.Column<DateOnly>(type: "date", nullable: true),
                requires_ack = table.Column<bool>(type: "boolean", nullable: false),
                status = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                response = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                return_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                cancel_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                cancel_cause = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                acknowledged_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                started_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                finished_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                finished_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                overdue_notified_for = table.Column<DateOnly>(type: "date", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_routings", x => x.id);
                table.CheckConstraint("ck_routings_cancel_cause", "(status = 'cancelled') = (cancel_cause IS NOT NULL)");
                table.CheckConstraint("ck_routings_cancel_cause_value", "cancel_cause IS NULL OR cancel_cause IN ('sender','record_closed','record_cancelled','access_removed','record_reassigned')");
                table.CheckConstraint("ck_routings_chain_depth", "chain_depth BETWEEN 0 AND 10");
                table.CheckConstraint("ck_routings_finished", "(status IN ('received','in_action')) = (finished_at_utc IS NULL)");
                table.CheckConstraint("ck_routings_info_no_due", "purpose NOT IN ('information','transfer') OR due_date IS NULL");
                table.CheckConstraint("ck_routings_not_self", "from_user_id <> to_user_id");
                table.CheckConstraint("ck_routings_priority", "priority IN ('low','medium','high','urgent')");
                table.CheckConstraint("ck_routings_purpose", "purpose IN ('action','response','coordination','information','delegation','transfer')");
                table.CheckConstraint("ck_routings_returned_reason", "status <> 'returned' OR return_reason IS NOT NULL");
                table.CheckConstraint("ck_routings_status", "status IN ('received','in_action','completed','returned','cancelled')");
                table.CheckConstraint("ck_routings_subject_kind", "subject_kind IN ('work_item','task')");
                table.ForeignKey(
                    name: "fk_routings_finished_by",
                    column: x => x.finished_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_routings_from",
                    column: x => x.from_user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_routings_parent",
                    column: x => x.parent_id,
                    principalSchema: "lawms",
                    principalTable: "routings",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_routings_resent_from",
                    column: x => x.resent_from_id,
                    principalSchema: "lawms",
                    principalTable: "routings",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_routings_send",
                    column: x => x.send_id,
                    principalSchema: "lawms",
                    principalTable: "routing_sends",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_routings_to",
                    column: x => x.to_user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_routings_work_items",
                    column: x => x.work_item_id,
                    principalSchema: "lawms",
                    principalTable: "work_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_inbox_settings_updated_by",
            schema: "lawms",
            table: "inbox_settings",
            column: "updated_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_routing_sends_from",
            schema: "lawms",
            table: "routing_sends",
            columns: new[] { "from_user_id", "created_at_utc" },
            descending: new[] { false, true });

        migrationBuilder.CreateIndex(
            name: "ix_routing_sends_subject",
            schema: "lawms",
            table: "routing_sends",
            columns: new[] { "subject_kind", "subject_id" });

        migrationBuilder.CreateIndex(
            name: "ix_routing_sends_work_item",
            schema: "lawms",
            table: "routing_sends",
            column: "work_item_id");

        migrationBuilder.CreateIndex(
            name: "ix_routings_due_open",
            schema: "lawms",
            table: "routings",
            column: "due_date",
            filter: "status IN ('received','in_action') AND due_date IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_routings_finished_by",
            schema: "lawms",
            table: "routings",
            column: "finished_by_id",
            filter: "finished_by_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_routings_from_all",
            schema: "lawms",
            table: "routings",
            columns: new[] { "from_user_id", "created_at_utc" },
            descending: new[] { false, true });

        migrationBuilder.CreateIndex(
            name: "ix_routings_from_open",
            schema: "lawms",
            table: "routings",
            columns: new[] { "from_user_id", "created_at_utc" },
            descending: new[] { false, true },
            filter: "status IN ('received','in_action')");

        migrationBuilder.CreateIndex(
            name: "ix_routings_item_open",
            schema: "lawms",
            table: "routings",
            column: "work_item_id",
            filter: "status IN ('received','in_action')");

        migrationBuilder.CreateIndex(
            name: "ix_routings_parent",
            schema: "lawms",
            table: "routings",
            column: "parent_id",
            filter: "parent_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_routings_resent_from",
            schema: "lawms",
            table: "routings",
            column: "resent_from_id",
            filter: "resent_from_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_routings_send",
            schema: "lawms",
            table: "routings",
            column: "send_id");

        migrationBuilder.CreateIndex(
            name: "ix_routings_subject",
            schema: "lawms",
            table: "routings",
            columns: new[] { "subject_kind", "subject_id", "created_at_utc" },
            descending: new[] { false, false, true });

        migrationBuilder.CreateIndex(
            name: "ix_routings_to_all",
            schema: "lawms",
            table: "routings",
            columns: new[] { "to_user_id", "created_at_utc" },
            descending: new[] { false, true });

        migrationBuilder.CreateIndex(
            name: "ix_routings_to_open",
            schema: "lawms",
            table: "routings",
            columns: new[] { "to_user_id", "created_at_utc" },
            descending: new[] { false, true },
            filter: "status IN ('received','in_action')");

        migrationBuilder.CreateIndex(
            name: "ix_routings_work_item",
            schema: "lawms",
            table: "routings",
            column: "work_item_id");

        migrationBuilder.CreateIndex(
            name: "ux_routings_one_delegation",
            schema: "lawms",
            table: "routings",
            columns: new[] { "subject_kind", "subject_id" },
            unique: true,
            filter: "purpose = 'delegation' AND status IN ('received','in_action')");

        migrationBuilder.CreateIndex(
            name: "ux_routings_ref_number",
            schema: "lawms",
            table: "routings",
            columns: new[] { "reference_year", "reference_number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ux_routings_reference",
            schema: "lawms",
            table: "routings",
            column: "reference",
            unique: true);

        // 04-schema §2–§3: per-year reference counter, the settings row, and search by instructions (only when pg_trgm is installed, like F05 / F06).
        migrationBuilder.Sql("""
            CREATE TABLE lawms.routing_counters (
                year integer NOT NULL CONSTRAINT pk_routing_counters PRIMARY KEY,
                last_value integer NOT NULL CONSTRAINT ck_routing_counters_value CHECK (last_value >= 0));
            INSERT INTO lawms.inbox_settings (id) VALUES (1) ON CONFLICT DO NOTHING;
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM pg_extension WHERE extname = 'pg_trgm') THEN
                    EXECUTE 'CREATE INDEX IF NOT EXISTS ix_routings_instructions_trgm ON lawms.routings USING gin (lower(instructions) gin_trgm_ops)';
                END IF;
            END $$;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP TABLE IF EXISTS lawms.routing_counters;");

        migrationBuilder.DropTable(
            name: "inbox_settings",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "routings",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "routing_sends",
            schema: "lawms");
    }
}
