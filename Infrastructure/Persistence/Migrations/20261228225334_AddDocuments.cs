using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261228225334_AddDocuments : Migration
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

        migrationBuilder.CreateTable(
            name: "documents",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                reference = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                reference_year = table.Column<int>(type: "integer", nullable: false),
                reference_number = table.Column<int>(type: "integer", nullable: false),
                title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                category_id = table.Column<Guid>(type: "uuid", nullable: false),
                description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                last_version = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                current_version = table.Column<int>(type: "integer", nullable: true, defaultValue: 1),
                confidentiality = table.Column<string>(type: "character varying(15)", maxLength: 15, nullable: false),
                audience = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false, defaultValue: "record"),
                work_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                task_id = table.Column<Guid>(type: "uuid", nullable: true),
                report_id = table.Column<Guid>(type: "uuid", nullable: true),
                correspondence_id = table.Column<Guid>(type: "uuid", nullable: true),
                legal_hold_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                legal_hold_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                legal_hold_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                created_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                archived_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                archived_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                archive_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_documents", x => x.id);
                table.CheckConstraint("ck_documents_archive", "num_nonnulls(archived_at_utc, archived_by_id, archive_reason) IN (0, 3)");
                table.CheckConstraint("ck_documents_audience", "audience = 'record' OR confidentiality = 'restricted'");
                table.CheckConstraint("ck_documents_audience_value", "audience IN ('record','named')");
                table.CheckConstraint("ck_documents_confidentiality", "confidentiality IN ('internal','restricted')");
                table.CheckConstraint("ck_documents_current", "current_version BETWEEN 1 AND last_version");
                table.CheckConstraint("ck_documents_hold", "num_nonnulls(legal_hold_at_utc, legal_hold_by_id, legal_hold_reason) IN (0, 3)");
                table.CheckConstraint("ck_documents_last_version", "last_version BETWEEN 1 AND 50");
                table.CheckConstraint("ck_documents_one_link", "num_nonnulls(task_id, report_id, correspondence_id) <= 1");
                table.CheckConstraint("ck_documents_unlinked", "confidentiality = 'internal' OR audience = 'named' OR num_nonnulls(work_item_id, task_id, report_id, correspondence_id) > 0");
                table.ForeignKey(
                    name: "fk_documents_archived_by",
                    column: x => x.archived_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_documents_category",
                    column: x => x.category_id,
                    principalSchema: "lawms",
                    principalTable: "lookup_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_documents_correspondence",
                    column: x => x.correspondence_id,
                    principalSchema: "lawms",
                    principalTable: "correspondence",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_documents_created_by",
                    column: x => x.created_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_documents_legal_hold_by",
                    column: x => x.legal_hold_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_documents_reports",
                    column: x => x.report_id,
                    principalSchema: "lawms",
                    principalTable: "reports",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_documents_tasks",
                    column: x => x.task_id,
                    principalSchema: "lawms",
                    principalTable: "tasks",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_documents_work_items",
                    column: x => x.work_item_id,
                    principalSchema: "lawms",
                    principalTable: "work_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "document_activities",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                document_id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                actor_id = table.Column<Guid>(type: "uuid", nullable: true),
                occurred_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                data = table.Column<string>(type: "jsonb", nullable: false, defaultValue: "{}")
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_document_activities", x => x.id);
                table.ForeignKey(
                    name: "fk_document_activities_actor",
                    column: x => x.actor_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_document_activities_documents",
                    column: x => x.document_id,
                    principalSchema: "lawms",
                    principalTable: "documents",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "document_people",
            schema: "lawms",
            columns: table => new
            {
                document_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                added_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                added_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_document_people", x => new { x.document_id, x.user_id });
                table.ForeignKey(
                    name: "fk_document_people_added_by",
                    column: x => x.added_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_document_people_documents",
                    column: x => x.document_id,
                    principalSchema: "lawms",
                    principalTable: "documents",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_document_people_user",
                    column: x => x.user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "document_versions",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                document_id = table.Column<Guid>(type: "uuid", nullable: false),
                number = table.Column<int>(type: "integer", nullable: false),
                original_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                extension = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                content_type = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                size_bytes = table.Column<long>(type: "bigint", nullable: false),
                sha256 = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                storage_key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                scan_status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                scan_engine = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                scanned_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                uploaded_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                uploaded_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                approved_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                approved_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                approved_by_default = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                purged_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                withdrawn_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                withdrawn_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                withdraw_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_document_versions", x => x.id);
                table.CheckConstraint("ck_document_versions_approved", "(approved_at_utc IS NULL) = (approved_by_id IS NULL)");
                table.CheckConstraint("ck_document_versions_default", "NOT approved_by_default OR (approved_by_id IS NOT NULL AND approved_by_id = uploaded_by_id)");
                table.CheckConstraint("ck_document_versions_kind", "kind IN ('pdf','word','excel','powerpoint','markdown','text','csv','image')");
                table.CheckConstraint("ck_document_versions_not_own", "approved_by_id IS NULL OR approved_by_id <> uploaded_by_id OR approved_by_default");
                table.CheckConstraint("ck_document_versions_number", "number BETWEEN 1 AND 50");
                table.CheckConstraint("ck_document_versions_scan", "scan_status IN ('clean','pending','skipped')");
                table.CheckConstraint("ck_document_versions_size", "size_bytes > 0");
                table.CheckConstraint("ck_document_versions_withdrawn", "num_nonnulls(withdrawn_at_utc, withdrawn_by_id, withdraw_reason) IN (0, 3)");
                table.CheckConstraint("ck_document_versions_withdrawn_approved", "withdrawn_at_utc IS NULL OR approved_at_utc IS NULL");
                table.ForeignKey(
                    name: "fk_document_versions_approved_by",
                    column: x => x.approved_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_document_versions_documents",
                    column: x => x.document_id,
                    principalSchema: "lawms",
                    principalTable: "documents",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_document_versions_uploaded_by",
                    column: x => x.uploaded_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_document_versions_withdrawn_by",
                    column: x => x.withdrawn_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.AddCheckConstraint(
            name: "ck_routings_subject_kind",
            schema: "lawms",
            table: "routings",
            sql: "subject_kind IN ('work_item','task','report','correspondence','document')");

        migrationBuilder.AddCheckConstraint(
            name: "ck_routing_sends_subject_kind",
            schema: "lawms",
            table: "routing_sends",
            sql: "subject_kind IN ('work_item','task','report','correspondence','document')");

        migrationBuilder.CreateIndex(
            name: "ix_document_activities",
            schema: "lawms",
            table: "document_activities",
            columns: new[] { "document_id", "occurred_at_utc" },
            descending: new[] { false, true });

        migrationBuilder.CreateIndex(
            name: "ix_document_activities_actor",
            schema: "lawms",
            table: "document_activities",
            column: "actor_id");

        migrationBuilder.CreateIndex(
            name: "ix_document_people_added_by",
            schema: "lawms",
            table: "document_people",
            column: "added_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_document_people_user",
            schema: "lawms",
            table: "document_people",
            columns: new[] { "user_id", "document_id" });

        migrationBuilder.CreateIndex(
            name: "ix_document_versions_approved_by",
            schema: "lawms",
            table: "document_versions",
            column: "approved_by_id",
            filter: "approved_by_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_document_versions_pending_scan",
            schema: "lawms",
            table: "document_versions",
            column: "uploaded_at_utc",
            filter: "scan_status = 'pending' AND purged_at_utc IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_document_versions_uploaded_by",
            schema: "lawms",
            table: "document_versions",
            column: "uploaded_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_document_versions_withdrawn_by",
            schema: "lawms",
            table: "document_versions",
            column: "withdrawn_by_id",
            filter: "withdrawn_by_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ux_document_versions_number",
            schema: "lawms",
            table: "document_versions",
            columns: new[] { "document_id", "number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ux_document_versions_storage",
            schema: "lawms",
            table: "document_versions",
            column: "storage_key",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_documents_archived_by",
            schema: "lawms",
            table: "documents",
            column: "archived_by_id",
            filter: "archived_by_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_documents_category",
            schema: "lawms",
            table: "documents",
            column: "category_id");

        migrationBuilder.CreateIndex(
            name: "ix_documents_creator",
            schema: "lawms",
            table: "documents",
            columns: new[] { "created_by_id", "updated_at_utc" },
            descending: new[] { false, true });

        migrationBuilder.CreateIndex(
            name: "ix_documents_hold",
            schema: "lawms",
            table: "documents",
            column: "legal_hold_at_utc",
            filter: "legal_hold_at_utc IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_documents_item",
            schema: "lawms",
            table: "documents",
            column: "work_item_id",
            filter: "work_item_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_documents_legal_hold_by",
            schema: "lawms",
            table: "documents",
            column: "legal_hold_by_id",
            filter: "legal_hold_by_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_documents_letter",
            schema: "lawms",
            table: "documents",
            column: "correspondence_id",
            filter: "correspondence_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_documents_list",
            schema: "lawms",
            table: "documents",
            columns: new[] { "updated_at_utc", "id" },
            descending: new bool[0],
            filter: "archived_at_utc IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_documents_report",
            schema: "lawms",
            table: "documents",
            column: "report_id",
            filter: "report_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_documents_task",
            schema: "lawms",
            table: "documents",
            column: "task_id",
            filter: "task_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ux_documents_number",
            schema: "lawms",
            table: "documents",
            columns: new[] { "reference_year", "reference_number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ux_documents_reference",
            schema: "lawms",
            table: "documents",
            column: "reference",
            unique: true);

        migrationBuilder.Sql("""
            CREATE TABLE lawms.document_counters (
                year        int PRIMARY KEY,
                last_value  int NOT NULL
            );

            -- DR3: the file of a version never changes, in code or in the database.
            CREATE FUNCTION lawms.document_versions_lock() RETURNS trigger LANGUAGE plpgsql AS $fn$
            BEGIN
              IF (NEW.document_id, NEW.number, NEW.original_name, NEW.extension, NEW.kind, NEW.content_type, NEW.size_bytes,
                  NEW.sha256, NEW.storage_key, NEW.uploaded_by_id, NEW.uploaded_at_utc)
                 IS DISTINCT FROM
                 (OLD.document_id, OLD.number, OLD.original_name, OLD.extension, OLD.kind, OLD.content_type, OLD.size_bytes,
                  OLD.sha256, OLD.storage_key, OLD.uploaded_by_id, OLD.uploaded_at_utc) THEN
                RAISE EXCEPTION 'document version is immutable' USING ERRCODE = 'check_violation';
              END IF;
              RETURN NEW;
            END $fn$;
            CREATE TRIGGER trg_document_versions_lock BEFORE UPDATE ON lawms.document_versions
              FOR EACH ROW EXECUTE FUNCTION lawms.document_versions_lock();

            -- DR12: a held document, and any of its versions, cannot be deleted. When the versions go with their document,
            -- its row is already gone here: the first trigger has decided.
            CREATE FUNCTION lawms.documents_hold_guard() RETURNS trigger LANGUAGE plpgsql AS $fn$
            DECLARE held boolean;
            BEGIN
              IF TG_TABLE_NAME = 'documents' THEN
                held := OLD.legal_hold_at_utc IS NOT NULL;
              ELSE
                SELECT d.legal_hold_at_utc IS NOT NULL INTO held FROM lawms.documents d WHERE d.id = OLD.document_id;
              END IF;
              IF held THEN
                RAISE EXCEPTION 'document is under legal hold' USING ERRCODE = 'restrict_violation';
              END IF;
              RETURN OLD;
            END $fn$;
            CREATE TRIGGER trg_documents_hold BEFORE DELETE ON lawms.documents
              FOR EACH ROW EXECUTE FUNCTION lawms.documents_hold_guard();
            CREATE TRIGGER trg_document_versions_hold BEFORE DELETE ON lawms.document_versions
              FOR EACH ROW EXECUTE FUNCTION lawms.documents_hold_guard();
            """);
        migrationBuilder.Sql(GrantNewPermissionsSql);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Documents are gone after this, held ones too; their files stay until the orphan cleanup (04-schema, "Rolling back").
        // The old check constraints come back last, when no routing about a document is left.
        migrationBuilder.Sql("""
            DELETE FROM lawms.role_claims WHERE claim_type = 'permissions'
               AND claim_value IN ('documents.create', 'documents.manage', 'documents.delete');
            DELETE FROM lawms.pending_actions WHERE kind = 'routing.act'
               AND subject_id IN (SELECT id::text FROM lawms.routings WHERE subject_kind = 'document');
            DELETE FROM lawms.notifications WHERE subject_kind = 'document' OR category = 'documents';
            DELETE FROM lawms.notifications WHERE subject_kind = 'routing'
               AND subject_id IN (SELECT id::text FROM lawms.routings WHERE subject_kind = 'document');
            DELETE FROM lawms.kpi_facts WHERE subject_kind = 'routing'
               AND subject_id IN (SELECT id FROM lawms.routings WHERE subject_kind = 'document');
            DELETE FROM lawms.routings WHERE subject_kind = 'document';
            DELETE FROM lawms.routing_sends WHERE subject_kind = 'document';

            DROP TRIGGER IF EXISTS trg_document_versions_hold ON lawms.document_versions;
            DROP TRIGGER IF EXISTS trg_document_versions_lock ON lawms.document_versions;
            DROP TRIGGER IF EXISTS trg_documents_hold ON lawms.documents;
            DROP FUNCTION IF EXISTS lawms.documents_hold_guard();
            DROP FUNCTION IF EXISTS lawms.document_versions_lock();
            DROP TABLE IF EXISTS lawms.document_counters;
            """);

        migrationBuilder.DropTable(
            name: "document_activities",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "document_people",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "document_versions",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "documents",
            schema: "lawms");

        migrationBuilder.DropCheckConstraint(
            name: "ck_routings_subject_kind",
            schema: "lawms",
            table: "routings");

        migrationBuilder.DropCheckConstraint(
            name: "ck_routing_sends_subject_kind",
            schema: "lawms",
            table: "routing_sends");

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
    }

    /// <summary>Same as AddCorrespondence: existing system roles get the new permissions once, and their users a fresh security stamp.</summary>
    private const string GrantNewPermissionsSql = """
        WITH grants(role_name, permission, grp, display_name) AS (VALUES
            ('manager',  'documents.create', 'documents', 'Add documents'),
            ('manager',  'documents.manage', 'documents', 'Manage any document'),
            ('manager',  'documents.delete', 'documents', 'Delete archived documents'),
            ('leader',   'documents.create', 'documents', 'Add documents'),
            ('leader',   'documents.manage', 'documents', 'Manage any document'),
            ('employee', 'documents.create', 'documents', 'Add documents')),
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
