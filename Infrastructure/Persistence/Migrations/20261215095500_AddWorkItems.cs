using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261215095500_AddWorkItems : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "deleted_records",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                record_kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                record_id = table.Column<Guid>(type: "uuid", nullable: false),
                reference = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                confidentiality = table.Column<string>(type: "character varying(15)", maxLength: 15, nullable: false),
                category_code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                created_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                archived_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                archived_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                archive_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                deleted_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                deleted_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                delete_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                summary = table.Column<string>(type: "jsonb", nullable: false),
                files_purged_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_deleted_records", x => x.id);
                table.ForeignKey(
                    name: "fk_deleted_records_archived_by",
                    column: x => x.archived_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_deleted_records_created_by",
                    column: x => x.created_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_deleted_records_deleted_by",
                    column: x => x.deleted_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "work_item_settings",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false),
                closure_approval = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false, defaultValue: "one_stage"),
                default_due_days = table.Column<int>(type: "integer", nullable: false, defaultValue: 30),
                restricted_view_audit_minutes = table.Column<int>(type: "integer", nullable: false, defaultValue: 10),
                attachments_enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                attachment_max_file_mb = table.Column<int>(type: "integer", nullable: false, defaultValue: 25),
                attachment_max_files_per_upload = table.Column<int>(type: "integer", nullable: false, defaultValue: 10),
                attachment_item_quota_mb = table.Column<int>(type: "integer", nullable: false, defaultValue: 500),
                attachment_disabled_kinds = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'::text[]"),
                attachment_keep_removed_days = table.Column<int>(type: "integer", nullable: false, defaultValue: 30),
                delete_after_archive_days = table.Column<int>(type: "integer", nullable: false, defaultValue: 30),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                updated_by_id = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_work_item_settings", x => x.id);
                table.CheckConstraint("ck_work_item_settings_audit", "restricted_view_audit_minutes BETWEEN 0 AND 1440");
                table.CheckConstraint("ck_work_item_settings_closure", "closure_approval IN ('none','one_stage')");
                table.CheckConstraint("ck_work_item_settings_delete", "delete_after_archive_days BETWEEN 0 AND 365");
                table.CheckConstraint("ck_work_item_settings_due", "default_due_days BETWEEN 1 AND 365");
                table.CheckConstraint("ck_work_item_settings_file", "attachment_max_file_mb BETWEEN 1 AND 100");
                table.CheckConstraint("ck_work_item_settings_files", "attachment_max_files_per_upload BETWEEN 1 AND 20");
                table.CheckConstraint("ck_work_item_settings_keep", "attachment_keep_removed_days BETWEEN 1 AND 365");
                table.CheckConstraint("ck_work_item_settings_quota", "attachment_item_quota_mb BETWEEN 10 AND 5000");
                table.CheckConstraint("ck_work_item_settings_singleton", "id = 1");
                table.ForeignKey(
                    name: "fk_work_item_settings_updated_by",
                    column: x => x.updated_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "work_items",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                reference = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                reference_year = table.Column<int>(type: "integer", nullable: false),
                reference_number = table.Column<int>(type: "integer", nullable: false),
                title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                description = table.Column<string>(type: "text", nullable: true),
                category_id = table.Column<Guid>(type: "uuid", nullable: false),
                priority = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                confidentiality = table.Column<string>(type: "character varying(15)", maxLength: 15, nullable: false),
                status = table.Column<string>(type: "character varying(15)", maxLength: 15, nullable: false),
                owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                start_date = table.Column<DateOnly>(type: "date", nullable: false),
                due_date = table.Column<DateOnly>(type: "date", nullable: false),
                status_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                outcome = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                exception_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                closed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                closed_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                archived_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                archived_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                archive_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_work_items", x => x.id);
                table.CheckConstraint("ck_work_items_archived", "archived_at_utc IS NULL OR status IN ('closed','cancelled')");
                table.CheckConstraint("ck_work_items_archived_by", "(archived_at_utc IS NULL) = (archived_by_id IS NULL)");
                table.CheckConstraint("ck_work_items_closed", "(status = 'closed') = (closed_at_utc IS NOT NULL)");
                table.CheckConstraint("ck_work_items_confidentiality", "confidentiality IN ('internal','confidential','restricted')");
                table.CheckConstraint("ck_work_items_dates", "due_date >= start_date");
                table.CheckConstraint("ck_work_items_description", "char_length(description) <= 8000");
                table.CheckConstraint("ck_work_items_priority", "priority IN ('low','medium','high','urgent')");
                table.CheckConstraint("ck_work_items_status", "status IN ('open','in_progress','in_review','on_hold','closed','cancelled')");
                table.ForeignKey(
                    name: "fk_work_items_archived_by",
                    column: x => x.archived_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_work_items_category",
                    column: x => x.category_id,
                    principalSchema: "lawms",
                    principalTable: "lookup_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_work_items_closed_by",
                    column: x => x.closed_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_work_items_created_by",
                    column: x => x.created_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_work_items_owner",
                    column: x => x.owner_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "work_item_activities",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                work_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                actor_id = table.Column<Guid>(type: "uuid", nullable: false),
                occurred_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                data = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_work_item_activities", x => x.id);
                table.ForeignKey(
                    name: "fk_work_item_activities_actor",
                    column: x => x.actor_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_work_item_activities_work_items",
                    column: x => x.work_item_id,
                    principalSchema: "lawms",
                    principalTable: "work_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "work_item_attachments",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                work_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                original_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                extension = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                content_type = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                size_bytes = table.Column<long>(type: "bigint", nullable: false),
                sha256 = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                storage_key = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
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
                table.PrimaryKey("pk_work_item_attachments", x => x.id);
                table.CheckConstraint("ck_work_item_attachments_kind", "kind IN ('pdf','word','excel','powerpoint','markdown','text','csv','image')");
                table.CheckConstraint("ck_work_item_attachments_removed", "(removed_at_utc IS NULL) = (removed_by_id IS NULL)");
                table.CheckConstraint("ck_work_item_attachments_scan", "scan_status IN ('clean','pending','skipped')");
                table.CheckConstraint("ck_work_item_attachments_size", "size_bytes > 0");
                table.ForeignKey(
                    name: "fk_work_item_attachments_removed_by",
                    column: x => x.removed_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_work_item_attachments_uploaded_by",
                    column: x => x.uploaded_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_work_item_attachments_work_items",
                    column: x => x.work_item_id,
                    principalSchema: "lawms",
                    principalTable: "work_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "work_item_closure_requests",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                work_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                requested_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                approver_id = table.Column<Guid>(type: "uuid", nullable: false),
                outcome = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                exception_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                requested_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                decided_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                decided_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                decision_note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_work_item_closure_requests", x => x.id);
                table.CheckConstraint("ck_work_item_closure_requests_status", "status IN ('pending','approved','rejected','withdrawn')");
                table.ForeignKey(
                    name: "fk_work_item_closure_requests_approver",
                    column: x => x.approver_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_work_item_closure_requests_decided_by",
                    column: x => x.decided_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_work_item_closure_requests_requested_by",
                    column: x => x.requested_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_work_item_closure_requests_work_items",
                    column: x => x.work_item_id,
                    principalSchema: "lawms",
                    principalTable: "work_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "work_item_comments",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                work_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                author_id = table.Column<Guid>(type: "uuid", nullable: false),
                body = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                mentioned_user_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false, defaultValueSql: "'{}'::uuid[]"),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                edited_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                deleted_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_work_item_comments", x => x.id);
                table.CheckConstraint("ck_work_item_comments_body", "(deleted_at_utc IS NULL) = (body IS NOT NULL)");
                table.ForeignKey(
                    name: "fk_work_item_comments_author",
                    column: x => x.author_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_work_item_comments_work_items",
                    column: x => x.work_item_id,
                    principalSchema: "lawms",
                    principalTable: "work_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "work_item_people",
            schema: "lawms",
            columns: table => new
            {
                work_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                role = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                added_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                added_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_work_item_people", x => new { x.work_item_id, x.user_id });
                table.CheckConstraint("ck_work_item_people_role", "role IN ('owner','member','viewer','creator')");
                table.ForeignKey(
                    name: "fk_work_item_people_added_by",
                    column: x => x.added_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_work_item_people_users",
                    column: x => x.user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_work_item_people_work_items",
                    column: x => x.work_item_id,
                    principalSchema: "lawms",
                    principalTable: "work_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "work_item_updates",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                work_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                body = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                author_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_work_item_updates", x => x.id);
                table.CheckConstraint("ck_work_item_updates_kind", "kind IN ('update','obstacle','delay')");
                table.ForeignKey(
                    name: "fk_work_item_updates_author",
                    column: x => x.author_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_work_item_updates_work_items",
                    column: x => x.work_item_id,
                    principalSchema: "lawms",
                    principalTable: "work_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "work_item_update_requests",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                work_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                requested_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                requested_of_id = table.Column<Guid>(type: "uuid", nullable: false),
                message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                requested_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                answered_by_update_id = table.Column<Guid>(type: "uuid", nullable: true),
                closed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                close_reason = table.Column<string>(type: "character varying(15)", maxLength: 15, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_work_item_update_requests", x => x.id);
                table.CheckConstraint("ck_work_item_update_requests_close_reason", "close_reason IS NULL OR close_reason IN ('answered','reassigned','cancelled')");
                table.ForeignKey(
                    name: "fk_work_item_update_requests_requested_by",
                    column: x => x.requested_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_work_item_update_requests_requested_of",
                    column: x => x.requested_of_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_work_item_update_requests_update",
                    column: x => x.answered_by_update_id,
                    principalSchema: "lawms",
                    principalTable: "work_item_updates",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_work_item_update_requests_work_items",
                    column: x => x.work_item_id,
                    principalSchema: "lawms",
                    principalTable: "work_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_deleted_records_archived_by",
            schema: "lawms",
            table: "deleted_records",
            column: "archived_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_deleted_records_created_by",
            schema: "lawms",
            table: "deleted_records",
            column: "created_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_deleted_records_deleted_by",
            schema: "lawms",
            table: "deleted_records",
            column: "deleted_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_deleted_records_files_pending",
            schema: "lawms",
            table: "deleted_records",
            column: "deleted_at_utc",
            descending: new bool[0],
            filter: "files_purged_at_utc IS NULL");

        migrationBuilder.CreateIndex(
            name: "ux_deleted_records_kind_id",
            schema: "lawms",
            table: "deleted_records",
            columns: new[] { "record_kind", "record_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_work_item_activities_actor",
            schema: "lawms",
            table: "work_item_activities",
            column: "actor_id");

        migrationBuilder.CreateIndex(
            name: "ix_work_item_activities_item",
            schema: "lawms",
            table: "work_item_activities",
            columns: new[] { "work_item_id", "occurred_at_utc", "id" },
            descending: new[] { false, true, true });

        migrationBuilder.CreateIndex(
            name: "ix_work_item_attachments_item",
            schema: "lawms",
            table: "work_item_attachments",
            columns: new[] { "work_item_id", "uploaded_at_utc" },
            descending: new[] { false, true },
            filter: "removed_at_utc IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_work_item_attachments_pending_scan",
            schema: "lawms",
            table: "work_item_attachments",
            column: "uploaded_at_utc",
            filter: "scan_status = 'pending'");

        migrationBuilder.CreateIndex(
            name: "ix_work_item_attachments_purge",
            schema: "lawms",
            table: "work_item_attachments",
            column: "removed_at_utc",
            filter: "removed_at_utc IS NOT NULL AND purged_at_utc IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_work_item_attachments_removed_by",
            schema: "lawms",
            table: "work_item_attachments",
            column: "removed_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_work_item_attachments_uploaded_by",
            schema: "lawms",
            table: "work_item_attachments",
            column: "uploaded_by_id");

        migrationBuilder.CreateIndex(
            name: "ux_work_item_attachments_item_hash",
            schema: "lawms",
            table: "work_item_attachments",
            columns: new[] { "work_item_id", "sha256" },
            unique: true,
            filter: "removed_at_utc IS NULL");

        migrationBuilder.CreateIndex(
            name: "ux_work_item_attachments_storage",
            schema: "lawms",
            table: "work_item_attachments",
            column: "storage_key",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_work_item_closure_approver",
            schema: "lawms",
            table: "work_item_closure_requests",
            column: "approver_id",
            filter: "status = 'pending'");

        migrationBuilder.CreateIndex(
            name: "ix_work_item_closure_decided_by",
            schema: "lawms",
            table: "work_item_closure_requests",
            column: "decided_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_work_item_closure_requested_by",
            schema: "lawms",
            table: "work_item_closure_requests",
            column: "requested_by_id");

        migrationBuilder.CreateIndex(
            name: "ux_work_item_closure_pending",
            schema: "lawms",
            table: "work_item_closure_requests",
            column: "work_item_id",
            unique: true,
            filter: "status = 'pending'");

        migrationBuilder.CreateIndex(
            name: "ix_work_item_comments_author",
            schema: "lawms",
            table: "work_item_comments",
            column: "author_id");

        migrationBuilder.CreateIndex(
            name: "ix_work_item_comments_item",
            schema: "lawms",
            table: "work_item_comments",
            columns: new[] { "work_item_id", "created_at_utc", "id" });

        migrationBuilder.CreateIndex(
            name: "ix_work_item_people_added_by",
            schema: "lawms",
            table: "work_item_people",
            column: "added_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_work_item_people_item_role",
            schema: "lawms",
            table: "work_item_people",
            columns: new[] { "work_item_id", "role" });

        migrationBuilder.CreateIndex(
            name: "ix_work_item_people_user",
            schema: "lawms",
            table: "work_item_people",
            columns: new[] { "user_id", "work_item_id" });

        migrationBuilder.CreateIndex(
            name: "ux_work_item_people_owner",
            schema: "lawms",
            table: "work_item_people",
            column: "work_item_id",
            unique: true,
            filter: "role = 'owner'");

        migrationBuilder.CreateIndex(
            name: "ix_work_item_settings_updated_by",
            schema: "lawms",
            table: "work_item_settings",
            column: "updated_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_work_item_update_requests_requested_by",
            schema: "lawms",
            table: "work_item_update_requests",
            column: "requested_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_work_item_update_requests_requested_of",
            schema: "lawms",
            table: "work_item_update_requests",
            column: "requested_of_id");

        migrationBuilder.CreateIndex(
            name: "ix_work_item_update_requests_update",
            schema: "lawms",
            table: "work_item_update_requests",
            column: "answered_by_update_id");

        migrationBuilder.CreateIndex(
            name: "ux_work_item_update_requests_open",
            schema: "lawms",
            table: "work_item_update_requests",
            columns: new[] { "work_item_id", "requested_by_id" },
            unique: true,
            filter: "closed_at_utc IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_work_item_updates_author",
            schema: "lawms",
            table: "work_item_updates",
            column: "author_id");

        migrationBuilder.CreateIndex(
            name: "ix_work_item_updates_item",
            schema: "lawms",
            table: "work_item_updates",
            columns: new[] { "work_item_id", "created_at_utc", "id" },
            descending: new[] { false, true, true });

        migrationBuilder.CreateIndex(
            name: "ix_work_items_archived",
            schema: "lawms",
            table: "work_items",
            column: "archived_at_utc",
            descending: new bool[0],
            filter: "archived_at_utc IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_work_items_archived_by",
            schema: "lawms",
            table: "work_items",
            column: "archived_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_work_items_category",
            schema: "lawms",
            table: "work_items",
            column: "category_id");

        migrationBuilder.CreateIndex(
            name: "ix_work_items_closed_by",
            schema: "lawms",
            table: "work_items",
            column: "closed_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_work_items_confidentiality",
            schema: "lawms",
            table: "work_items",
            column: "confidentiality",
            filter: "confidentiality <> 'internal'");

        migrationBuilder.CreateIndex(
            name: "ix_work_items_created_by",
            schema: "lawms",
            table: "work_items",
            column: "created_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_work_items_not_archived",
            schema: "lawms",
            table: "work_items",
            columns: new[] { "status", "due_date" },
            filter: "archived_at_utc IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_work_items_owner_status",
            schema: "lawms",
            table: "work_items",
            columns: new[] { "owner_id", "status" });

        migrationBuilder.CreateIndex(
            name: "ux_work_items_reference",
            schema: "lawms",
            table: "work_items",
            column: "reference",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ux_work_items_year_number",
            schema: "lawms",
            table: "work_items",
            columns: new[] { "reference_year", "reference_number" },
            unique: true);

        migrationBuilder.Sql(TrigramSql);
        migrationBuilder.Sql("""
            CREATE INDEX ix_work_items_reference_prefix ON lawms.work_items (reference text_pattern_ops);
            CREATE TABLE lawms.work_item_counters (
                year integer NOT NULL CONSTRAINT pk_work_item_counters PRIMARY KEY,
                last_value integer NOT NULL CONSTRAINT ck_work_item_counters_value CHECK (last_value >= 0));
            INSERT INTO lawms.work_item_settings (id) VALUES (1) ON CONFLICT DO NOTHING;
            """);
        migrationBuilder.Sql(GrantNewPermissionsSql);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS lawms.work_item_counters;
            DROP INDEX IF EXISTS lawms.ix_work_items_title_trgm;
            DROP INDEX IF EXISTS lawms.ix_work_items_reference_prefix;
            DELETE FROM lawms.role_claims WHERE claim_type = 'permissions'
               AND claim_value IN ('work_items.manage', 'work_items.archive', 'work_items.delete');
            """);
        migrationBuilder.DropTable(
            name: "deleted_records",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "work_item_activities",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "work_item_attachments",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "work_item_closure_requests",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "work_item_comments",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "work_item_people",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "work_item_settings",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "work_item_update_requests",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "work_item_updates",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "work_items",
            schema: "lawms");
    }

    // pg_trgm makes title search fast (10-performance P3). If the server does not allow the
    // extension, search still works through ILIKE, only slower, so the migration does not fail.
    private const string TrigramSql = """
        DO $$
        BEGIN
            BEGIN
                CREATE EXTENSION IF NOT EXISTS pg_trgm;
            EXCEPTION WHEN insufficient_privilege OR undefined_file THEN
                RAISE NOTICE 'pg_trgm not available, title search uses a sequential scan';
            END;
            IF EXISTS (SELECT 1 FROM pg_extension WHERE extname = 'pg_trgm') THEN
                EXECUTE 'CREATE INDEX IF NOT EXISTS ix_work_items_title_trgm ON lawms.work_items USING gin (lower(title) gin_trgm_ops)';
            END IF;
        END $$;
        """;

    // Same pattern as AddNotifications: grant new permissions to the existing system roles
    // (DefaultRoles seeding is create-only) and refresh the stamps of their users.
    private const string GrantNewPermissionsSql = """
        WITH grants(role_name, permission, grp, display_name) AS (VALUES
            ('manager', 'work_items.manage',  'work_items', 'Manage any work item'),
            ('manager', 'work_items.archive', 'work_items', 'Archive and restore work items'),
            ('manager', 'work_items.delete',  'work_items', 'Permanently delete archived work items'),
            ('leader',  'work_items.manage',  'work_items', 'Manage any work item'),
            ('leader',  'work_items.archive', 'work_items', 'Archive and restore work items')),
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
