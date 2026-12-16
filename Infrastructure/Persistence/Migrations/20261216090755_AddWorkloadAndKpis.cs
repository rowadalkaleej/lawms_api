using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261216090755_AddWorkloadAndKpis : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "kpi_facts_removed",
            schema: "lawms",
            table: "deleted_records",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "kpi_history",
            schema: "lawms",
            table: "deleted_records",
            type: "character varying(10)",
            maxLength: 10,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "kpi_facts",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                occurred_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                occurred_on = table.Column<DateOnly>(type: "date", nullable: false),
                subject_kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                subject_id = table.Column<Guid>(type: "uuid", nullable: false),
                record_id = table.Column<Guid>(type: "uuid", nullable: false),
                work_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                level = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                category_id = table.Column<Guid>(type: "uuid", nullable: true),
                task_type_id = table.Column<Guid>(type: "uuid", nullable: true),
                outcome = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                priority = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                complexity = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                due_date = table.Column<DateOnly>(type: "date", nullable: true),
                on_time = table.Column<bool>(type: "boolean", nullable: true),
                extended = table.Column<bool>(type: "boolean", nullable: true),
                excused = table.Column<bool>(type: "boolean", nullable: true),
                working_minutes = table.Column<int>(type: "integer", nullable: true),
                acknowledge_minutes = table.Column<int>(type: "integer", nullable: true),
                reviewed = table.Column<bool>(type: "boolean", nullable: true),
                rework_count = table.Column<short>(type: "smallint", nullable: true),
                estimated_hours = table.Column<decimal>(type: "numeric(7,2)", precision: 7, scale: 2, nullable: true),
                actual_hours = table.Column<decimal>(type: "numeric(7,2)", precision: 7, scale: 2, nullable: true),
                score = table.Column<decimal>(type: "numeric(3,2)", precision: 3, scale: 2, nullable: true),
                purpose = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                source = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_kpi_facts", x => x.id);
                table.CheckConstraint("ck_kpi_facts_ack_minutes", "acknowledge_minutes IS NULL OR acknowledge_minutes >= 0");
                table.CheckConstraint("ck_kpi_facts_kind", "kind IN ('task_assigned','task_finished','review_decided','routing_finished','work_item_finished','task_evaluated','report_submitted','report_decided')");
                table.CheckConstraint("ck_kpi_facts_level", "level IN ('internal','confidential','restricted')");
                table.CheckConstraint("ck_kpi_facts_minutes", "working_minutes IS NULL OR working_minutes >= 0");
                table.CheckConstraint("ck_kpi_facts_score", "score IS NULL OR score BETWEEN 1 AND 5");
                table.CheckConstraint("ck_kpi_facts_source", "source IN ('live','backfill')");
                table.CheckConstraint("ck_kpi_facts_subject_kind", "subject_kind IN ('task','routing','work_item','report')");
                table.ForeignKey(
                    name: "fk_kpi_facts_user",
                    column: x => x.user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_kpi_facts_work_item",
                    column: x => x.work_item_id,
                    principalSchema: "lawms",
                    principalTable: "work_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "kpi_person_capacity",
            schema: "lawms",
            columns: table => new
            {
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                capacity_points = table.Column<short>(type: "smallint", nullable: false),
                reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                valid_until = table.Column<DateOnly>(type: "date", nullable: true),
                updated_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_kpi_person_capacity", x => x.user_id);
                table.CheckConstraint("ck_kpi_person_capacity_points", "capacity_points BETWEEN 0 AND 200");
                table.ForeignKey(
                    name: "fk_kpi_person_capacity_updated_by",
                    column: x => x.updated_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_kpi_person_capacity_user",
                    column: x => x.user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "kpi_settings",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false),
                capacity_points = table.Column<short>(type: "smallint", nullable: false),
                weight_simple = table.Column<short>(type: "smallint", nullable: false),
                weight_moderate = table.Column<short>(type: "smallint", nullable: false),
                weight_complex = table.Column<short>(type: "smallint", nullable: false),
                light_below_percent = table.Column<short>(type: "smallint", nullable: false),
                high_above_percent = table.Column<short>(type: "smallint", nullable: false),
                due_soon_days = table.Column<short>(type: "smallint", nullable: false),
                min_records = table.Column<short>(type: "smallint", nullable: false),
                good_rate_percent = table.Column<short>(type: "smallint", nullable: false),
                warn_rate_percent = table.Column<short>(type: "smallint", nullable: false),
                default_period = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                evaluation_edit_days = table.Column<short>(type: "smallint", nullable: false),
                overdue_alert_count = table.Column<short>(type: "smallint", nullable: false),
                digest_enabled = table.Column<bool>(type: "boolean", nullable: false),
                backfilled_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                updated_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_kpi_settings", x => x.id);
                table.CheckConstraint("ck_kpi_settings_capacity", "capacity_points BETWEEN 1 AND 200");
                table.CheckConstraint("ck_kpi_settings_due_soon", "due_soon_days BETWEEN 1 AND 30");
                table.CheckConstraint("ck_kpi_settings_edit_days", "evaluation_edit_days BETWEEN 0 AND 30");
                table.CheckConstraint("ck_kpi_settings_levels", "light_below_percent BETWEEN 1 AND 300 AND high_above_percent BETWEEN 1 AND 300 AND light_below_percent < high_above_percent");
                table.CheckConstraint("ck_kpi_settings_min_records", "min_records BETWEEN 1 AND 50");
                table.CheckConstraint("ck_kpi_settings_overdue_alert", "overdue_alert_count BETWEEN 1 AND 100");
                table.CheckConstraint("ck_kpi_settings_rates", "good_rate_percent BETWEEN 1 AND 100 AND warn_rate_percent BETWEEN 1 AND 100 AND warn_rate_percent < good_rate_percent");
                table.CheckConstraint("ck_kpi_settings_singleton", "id = 1");
                table.CheckConstraint("ck_kpi_settings_weights", "weight_simple BETWEEN 0 AND 10 AND weight_moderate BETWEEN 0 AND 10 AND weight_complex BETWEEN 0 AND 10");
                table.ForeignKey(
                    name: "fk_kpi_settings_updated_by",
                    column: x => x.updated_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "kpi_targets",
            schema: "lawms",
            columns: table => new
            {
                kpi_code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                target = table.Column<decimal>(type: "numeric(7,2)", precision: 7, scale: 2, nullable: false),
                direction = table.Column<string>(type: "character varying(6)", maxLength: 6, nullable: false),
                warn_margin = table.Column<decimal>(type: "numeric(7,2)", precision: 7, scale: 2, nullable: false),
                updated_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_kpi_targets", x => x.kpi_code);
                table.CheckConstraint("ck_kpi_targets_direction", "direction IN ('higher','lower')");
                table.CheckConstraint("ck_kpi_targets_margin", "warn_margin >= 0");
                table.ForeignKey(
                    name: "fk_kpi_targets_updated_by",
                    column: x => x.updated_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "task_delay_excuses",
            schema: "lawms",
            columns: table => new
            {
                task_id = table.Column<Guid>(type: "uuid", nullable: false),
                reason_kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                requested_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                requested_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                decision = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                decided_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                decided_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_task_delay_excuses", x => x.task_id);
                table.CheckConstraint("ck_task_delay_excuses_decision", "decision IS NULL OR decision IN ('approved','rejected')");
                table.CheckConstraint("ck_task_delay_excuses_kind", "reason_kind IN ('external_party','authority_schedule','waiting_information','other')");
                table.CheckConstraint("ck_task_delay_excuses_not_self", "decided_by_id IS NULL OR decided_by_id <> requested_by_id");
                table.ForeignKey(
                    name: "fk_task_delay_excuses_decided_by",
                    column: x => x.decided_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_task_delay_excuses_requested_by",
                    column: x => x.requested_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_task_delay_excuses_task",
                    column: x => x.task_id,
                    principalSchema: "lawms",
                    principalTable: "tasks",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "task_evaluations",
            schema: "lawms",
            columns: table => new
            {
                task_id = table.Column<Guid>(type: "uuid", nullable: false),
                assignee_id = table.Column<Guid>(type: "uuid", nullable: false),
                evaluator_id = table.Column<Guid>(type: "uuid", nullable: true),
                accuracy = table.Column<short>(type: "smallint", nullable: true),
                completeness = table.Column<short>(type: "smallint", nullable: true),
                timeliness = table.Column<short>(type: "smallint", nullable: true),
                professionalism = table.Column<short>(type: "smallint", nullable: true),
                responsiveness = table.Column<short>(type: "smallint", nullable: true),
                note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                evaluated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                evaluation_updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                self_accuracy = table.Column<short>(type: "smallint", nullable: true),
                self_completeness = table.Column<short>(type: "smallint", nullable: true),
                self_timeliness = table.Column<short>(type: "smallint", nullable: true),
                self_professionalism = table.Column<short>(type: "smallint", nullable: true),
                self_responsiveness = table.Column<short>(type: "smallint", nullable: true),
                self_note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                self_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_task_evaluations", x => x.task_id);
                table.CheckConstraint("ck_task_evaluations_accuracy", "accuracy IS NULL OR accuracy BETWEEN 1 AND 5");
                table.CheckConstraint("ck_task_evaluations_completeness", "completeness IS NULL OR completeness BETWEEN 1 AND 5");
                table.CheckConstraint("ck_task_evaluations_not_self", "evaluator_id IS NULL OR evaluator_id <> assignee_id");
                table.CheckConstraint("ck_task_evaluations_professionalism", "professionalism IS NULL OR professionalism BETWEEN 1 AND 5");
                table.CheckConstraint("ck_task_evaluations_responsiveness", "responsiveness IS NULL OR responsiveness BETWEEN 1 AND 5");
                table.CheckConstraint("ck_task_evaluations_self_accuracy", "self_accuracy IS NULL OR self_accuracy BETWEEN 1 AND 5");
                table.CheckConstraint("ck_task_evaluations_self_completeness", "self_completeness IS NULL OR self_completeness BETWEEN 1 AND 5");
                table.CheckConstraint("ck_task_evaluations_self_professionalism", "self_professionalism IS NULL OR self_professionalism BETWEEN 1 AND 5");
                table.CheckConstraint("ck_task_evaluations_self_responsiveness", "self_responsiveness IS NULL OR self_responsiveness BETWEEN 1 AND 5");
                table.CheckConstraint("ck_task_evaluations_self_timeliness", "self_timeliness IS NULL OR self_timeliness BETWEEN 1 AND 5");
                table.CheckConstraint("ck_task_evaluations_timeliness", "timeliness IS NULL OR timeliness BETWEEN 1 AND 5");
                table.ForeignKey(
                    name: "fk_task_evaluations_assignee",
                    column: x => x.assignee_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_task_evaluations_evaluator",
                    column: x => x.evaluator_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_task_evaluations_task",
                    column: x => x.task_id,
                    principalSchema: "lawms",
                    principalTable: "tasks",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "task_time_entries",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                task_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                work_date = table.Column<DateOnly>(type: "date", nullable: false),
                minutes = table.Column<int>(type: "integer", nullable: true),
                started_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                note = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                source = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_task_time_entries", x => x.id);
                table.CheckConstraint("ck_task_time_entries_minutes", "minutes IS NULL OR minutes BETWEEN 1 AND 1440 OR (source = 'migrated' AND minutes > 0)");
                table.CheckConstraint("ck_task_time_entries_running", "minutes IS NOT NULL OR started_at_utc IS NOT NULL");
                table.CheckConstraint("ck_task_time_entries_source", "source IN ('timer','manual','migrated')");
                table.ForeignKey(
                    name: "fk_task_time_entries_task",
                    column: x => x.task_id,
                    principalSchema: "lawms",
                    principalTable: "tasks",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_task_time_entries_user",
                    column: x => x.user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.AddCheckConstraint(
            name: "ck_deleted_records_kpi_history",
            schema: "lawms",
            table: "deleted_records",
            sql: "kpi_history IS NULL OR kpi_history IN ('keep','remove')");

        migrationBuilder.CreateIndex(
            name: "ix_kpi_facts_item",
            schema: "lawms",
            table: "kpi_facts",
            column: "work_item_id",
            filter: "work_item_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_kpi_facts_kind_day",
            schema: "lawms",
            table: "kpi_facts",
            columns: new[] { "kind", "occurred_on" })
            .Annotation("Npgsql:IndexInclude", new[] { "category_id", "work_item_id", "level" });

        migrationBuilder.CreateIndex(
            name: "ix_kpi_facts_record",
            schema: "lawms",
            table: "kpi_facts",
            column: "record_id");

        migrationBuilder.CreateIndex(
            name: "ix_kpi_facts_user_kind_day",
            schema: "lawms",
            table: "kpi_facts",
            columns: new[] { "user_id", "kind", "occurred_on" })
            .Annotation("Npgsql:IndexInclude", new[] { "work_item_id", "level", "outcome", "on_time", "working_minutes" });

        migrationBuilder.CreateIndex(
            name: "ux_kpi_facts_assigned",
            schema: "lawms",
            table: "kpi_facts",
            columns: new[] { "subject_id", "user_id", "occurred_on" },
            unique: true,
            filter: "kind = 'task_assigned'");

        migrationBuilder.CreateIndex(
            name: "ux_kpi_facts_single",
            schema: "lawms",
            table: "kpi_facts",
            columns: new[] { "kind", "subject_id" },
            unique: true,
            filter: "kind IN ('task_finished','work_item_finished','task_evaluated','routing_finished')");

        migrationBuilder.CreateIndex(
            name: "ix_kpi_person_capacity_updated_by",
            schema: "lawms",
            table: "kpi_person_capacity",
            column: "updated_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_kpi_settings_updated_by",
            schema: "lawms",
            table: "kpi_settings",
            column: "updated_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_kpi_targets_updated_by",
            schema: "lawms",
            table: "kpi_targets",
            column: "updated_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_task_delay_excuses_decided_by",
            schema: "lawms",
            table: "task_delay_excuses",
            column: "decided_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_task_delay_excuses_requested_by",
            schema: "lawms",
            table: "task_delay_excuses",
            column: "requested_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_task_evaluations_assignee",
            schema: "lawms",
            table: "task_evaluations",
            columns: new[] { "assignee_id", "created_at_utc" },
            descending: new[] { false, true });

        migrationBuilder.CreateIndex(
            name: "ix_task_evaluations_evaluator",
            schema: "lawms",
            table: "task_evaluations",
            column: "evaluator_id");

        migrationBuilder.CreateIndex(
            name: "ix_time_entries_task",
            schema: "lawms",
            table: "task_time_entries",
            column: "task_id");

        migrationBuilder.CreateIndex(
            name: "ix_time_entries_user_day",
            schema: "lawms",
            table: "task_time_entries",
            columns: new[] { "user_id", "work_date" });

        migrationBuilder.CreateIndex(
            name: "ux_time_entries_running",
            schema: "lawms",
            table: "task_time_entries",
            column: "user_id",
            unique: true,
            filter: "minutes IS NULL");

        // Feature 08: the settings row (03-design §10) — values written explicitly, no column defaults.
        migrationBuilder.Sql("""
            INSERT INTO lawms.kpi_settings (id, capacity_points, weight_simple, weight_moderate, weight_complex, light_below_percent,
                high_above_percent, due_soon_days, min_records, good_rate_percent, warn_rate_percent, default_period, evaluation_edit_days,
                overdue_alert_count, digest_enabled)
            VALUES (1, 20, 1, 2, 3, 60, 100, 7, 5, 85, 70, 'last_90', 7, 5, true)
            ON CONFLICT (id) DO NOTHING;
            """);

        // X12 / Q39: an existing single "actual hours" value becomes one migrated time entry, so actual_hours = sum of entries.
        migrationBuilder.Sql("""
            INSERT INTO lawms.task_time_entries (id, task_id, user_id, work_date, minutes, source, created_at_utc)
            SELECT gen_random_uuid(), t.id, COALESCE(t.assignee_id, t.created_by_id),
                   COALESCE((t.completed_at_utc AT TIME ZONE 'Asia/Riyadh')::date, t.start_date),
                   GREATEST(1, ROUND(t.actual_hours * 60)::int), 'migrated', now()
            FROM lawms.tasks t
            WHERE t.actual_hours IS NOT NULL AND t.actual_hours > 0;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "kpi_facts",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "kpi_person_capacity",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "kpi_settings",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "kpi_targets",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "task_delay_excuses",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "task_evaluations",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "task_time_entries",
            schema: "lawms");

        migrationBuilder.DropCheckConstraint(
            name: "ck_deleted_records_kpi_history",
            schema: "lawms",
            table: "deleted_records");

        migrationBuilder.DropColumn(
            name: "kpi_facts_removed",
            schema: "lawms",
            table: "deleted_records");

        migrationBuilder.DropColumn(
            name: "kpi_history",
            schema: "lawms",
            table: "deleted_records");
    }
}
