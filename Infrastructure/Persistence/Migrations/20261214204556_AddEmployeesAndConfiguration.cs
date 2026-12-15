using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261214204556_AddEmployeesAndConfiguration : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "job_title_id",
            schema: "lawms",
            table: "users",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "source",
            schema: "lawms",
            table: "user_roles",
            type: "character varying(20)",
            maxLength: 20,
            nullable: false,
            defaultValue: "direct");

        migrationBuilder.CreateTable(
            name: "audit_alerts",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                audit_log_id = table.Column<Guid>(type: "uuid", nullable: false),
                recipient_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                attempts = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)0),
                last_error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                sent_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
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

        migrationBuilder.CreateTable(
            name: "audit_event_recipients",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                action = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                role_id = table.Column<Guid>(type: "uuid", nullable: true),
                user_id = table.Column<Guid>(type: "uuid", nullable: true),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_audit_event_recipients", x => x.id);
                table.CheckConstraint("ck_audit_event_recipients_one_target", "(role_id IS NULL) <> (user_id IS NULL)");
                table.ForeignKey(
                    name: "fk_audit_event_recipients_roles",
                    column: x => x.role_id,
                    principalSchema: "lawms",
                    principalTable: "roles",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_audit_event_recipients_users",
                    column: x => x.user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "audit_event_settings",
            schema: "lawms",
            columns: table => new
            {
                action = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                is_enabled = table.Column<bool>(type: "boolean", nullable: false),
                notify_actor_supervisors = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                alerts_customized = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                updated_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_audit_event_settings", x => x.action);
                table.ForeignKey(
                    name: "fk_audit_event_settings_updated_by",
                    column: x => x.updated_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "audit_retention",
            schema: "lawms",
            columns: table => new
            {
                module = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                retention_days = table.Column<int>(type: "integer", nullable: true),
                updated_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_audit_retention", x => x.module);
                table.CheckConstraint("ck_audit_retention_min", "retention_days IS NULL OR retention_days >= 365");
                table.ForeignKey(
                    name: "fk_audit_retention_updated_by",
                    column: x => x.updated_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "audit_supervisions",
            schema: "lawms",
            columns: table => new
            {
                supervisor_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                employee_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_audit_supervisions", x => new { x.supervisor_user_id, x.employee_user_id });
                table.CheckConstraint("ck_audit_supervisions_not_self", "supervisor_user_id <> employee_user_id");
                table.ForeignKey(
                    name: "fk_audit_supervisions_created_by",
                    column: x => x.created_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_audit_supervisions_employee",
                    column: x => x.employee_user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_audit_supervisions_supervisor",
                    column: x => x.supervisor_user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "job_titles",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                name_en = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                name_ar = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                description_en = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                description_ar = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                is_system = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                sort_order = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_job_titles", x => x.id);
                table.CheckConstraint("ck_job_titles_code_format", "code ~ '^[a-z][a-z0-9_]{1,49}$'");
            });

        migrationBuilder.CreateTable(
            name: "lookup_items",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                list_key = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                name_en = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                name_ar = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                color = table.Column<string>(type: "character(7)", fixedLength: true, maxLength: 7, nullable: true),
                sort_order = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                is_system = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_lookup_items", x => x.id);
                table.UniqueConstraint("ux_lookup_items_id_list", x => new { x.id, x.list_key });
                table.CheckConstraint("ck_lookup_items_code_format", "code ~ '^[a-z][a-z0-9_]{1,49}$'");
                table.CheckConstraint("ck_lookup_items_color_format", "color IS NULL OR color ~ '^#[0-9A-Fa-f]{6}$'");
                table.CheckConstraint("ck_lookup_items_list_key_format", "list_key ~ '^[a-z][a-z0-9_]{1,49}$'");
            });

        migrationBuilder.CreateTable(
            name: "user_availability",
            schema: "lawms",
            columns: table => new
            {
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                available_from = table.Column<DateOnly>(type: "date", nullable: true),
                updated_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_user_availability", x => x.user_id);
                table.ForeignKey(
                    name: "fk_user_availability_updated_by",
                    column: x => x.updated_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_user_availability_users",
                    column: x => x.user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "job_title_roles",
            schema: "lawms",
            columns: table => new
            {
                job_title_id = table.Column<Guid>(type: "uuid", nullable: false),
                role_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_job_title_roles", x => new { x.job_title_id, x.role_id });
                table.ForeignKey(
                    name: "fk_job_title_roles_job_titles",
                    column: x => x.job_title_id,
                    principalSchema: "lawms",
                    principalTable: "job_titles",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_job_title_roles_roles",
                    column: x => x.role_id,
                    principalSchema: "lawms",
                    principalTable: "roles",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        // 03-design §3.5: free-text titles become job titles with NO roles, so nobody's access changes.
        migrationBuilder.Sql(ConvertFreeTextTitlesSql);
        migrationBuilder.DropColumn(name: "job_title_ar", schema: "lawms", table: "users");
        migrationBuilder.DropColumn(name: "job_title_en", schema: "lawms", table: "users");

        // Case-insensitive English names (expression indexes, not expressible in the EF model).
        migrationBuilder.Sql("CREATE UNIQUE INDEX ux_job_titles_name_en ON lawms.job_titles (lower(name_en));");
        migrationBuilder.Sql("CREATE UNIQUE INDEX ux_lookup_items_list_name_en ON lawms.lookup_items (list_key, lower(name_en));");

        // 03-design §2: existing databases get the new permissions on the system roles (DefaultRoles covers new ones);
        // the Leader role is now labelled Supervisor (no teams). Members of changed roles must sign in again.
        migrationBuilder.Sql(GrantNewPermissionsSql);

        migrationBuilder.CreateIndex(
            name: "ix_users_job_title_id",
            schema: "lawms",
            table: "users",
            column: "job_title_id");

        migrationBuilder.AddCheckConstraint(
            name: "ck_user_roles_source",
            schema: "lawms",
            table: "user_roles",
            sql: "source IN ('direct','job_title')");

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

        migrationBuilder.CreateIndex(
            name: "ix_audit_event_recipients_role_id",
            schema: "lawms",
            table: "audit_event_recipients",
            column: "role_id");

        migrationBuilder.CreateIndex(
            name: "ix_audit_event_recipients_user_id",
            schema: "lawms",
            table: "audit_event_recipients",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "ux_audit_event_recipients_role",
            schema: "lawms",
            table: "audit_event_recipients",
            columns: new[] { "action", "role_id" },
            unique: true,
            filter: "role_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ux_audit_event_recipients_user",
            schema: "lawms",
            table: "audit_event_recipients",
            columns: new[] { "action", "user_id" },
            unique: true,
            filter: "user_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_audit_event_settings_updated_by_id",
            schema: "lawms",
            table: "audit_event_settings",
            column: "updated_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_audit_retention_updated_by_id",
            schema: "lawms",
            table: "audit_retention",
            column: "updated_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_audit_supervisions_created_by_id",
            schema: "lawms",
            table: "audit_supervisions",
            column: "created_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_audit_supervisions_employee",
            schema: "lawms",
            table: "audit_supervisions",
            column: "employee_user_id");

        migrationBuilder.CreateIndex(
            name: "ix_job_title_roles_role_id",
            schema: "lawms",
            table: "job_title_roles",
            column: "role_id");

        migrationBuilder.CreateIndex(
            name: "ux_job_titles_code",
            schema: "lawms",
            table: "job_titles",
            column: "code",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ux_job_titles_name_ar",
            schema: "lawms",
            table: "job_titles",
            column: "name_ar",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_lookup_items_list_sort",
            schema: "lawms",
            table: "lookup_items",
            columns: new[] { "list_key", "sort_order" },
            filter: "is_active");

        migrationBuilder.CreateIndex(
            name: "ux_lookup_items_list_code",
            schema: "lawms",
            table: "lookup_items",
            columns: new[] { "list_key", "code" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ux_lookup_items_list_name_ar",
            schema: "lawms",
            table: "lookup_items",
            columns: new[] { "list_key", "name_ar" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_user_availability_available_from",
            schema: "lawms",
            table: "user_availability",
            column: "available_from",
            filter: "available_from IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_user_availability_updated_by_id",
            schema: "lawms",
            table: "user_availability",
            column: "updated_by_id");

        migrationBuilder.AddForeignKey(
            name: "fk_users_job_titles",
            schema: "lawms",
            table: "users",
            column: "job_title_id",
            principalSchema: "lawms",
            principalTable: "job_titles",
            principalColumn: "id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "job_title_ar", schema: "lawms", table: "users", type: "character varying(150)", maxLength: 150, nullable: true);
        migrationBuilder.AddColumn<string>(
            name: "job_title_en", schema: "lawms", table: "users", type: "character varying(150)", maxLength: 150, nullable: true);
        migrationBuilder.Sql("""
            UPDATE lawms.users u SET job_title_en = jt.name_en, job_title_ar = jt.name_ar
              FROM lawms.job_titles jt WHERE jt.id = u.job_title_id;
            """);

        migrationBuilder.DropForeignKey(
            name: "fk_users_job_titles",
            schema: "lawms",
            table: "users");

        migrationBuilder.DropTable(
            name: "audit_alerts",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "audit_event_recipients",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "audit_event_settings",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "audit_retention",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "audit_supervisions",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "job_title_roles",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "lookup_items",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "user_availability",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "job_titles",
            schema: "lawms");

        migrationBuilder.DropIndex(
            name: "ix_users_job_title_id",
            schema: "lawms",
            table: "users");

        migrationBuilder.DropCheckConstraint(
            name: "ck_user_roles_source",
            schema: "lawms",
            table: "user_roles");

        migrationBuilder.DropColumn(
            name: "job_title_id",
            schema: "lawms",
            table: "users");

        migrationBuilder.DropColumn(
            name: "source",
            schema: "lawms",
            table: "user_roles");
    }

    private const string ConvertFreeTextTitlesSql = """
        DO $$
        DECLARE conflicts text;
        BEGIN
            CREATE TEMP TABLE _titles ON COMMIT DROP AS
            SELECT DISTINCT
                   left(coalesce(nullif(btrim(job_title_en), ''), btrim(job_title_ar)), 150) AS en,
                   left(coalesce(nullif(btrim(job_title_ar), ''), btrim(job_title_en)), 150) AS ar
              FROM lawms.users
             WHERE coalesce(btrim(job_title_en), '') <> '' OR coalesce(btrim(job_title_ar), '') <> '';

            SELECT string_agg(DISTINCT x, ' | ') INTO conflicts FROM (
                SELECT lower(en) AS x FROM _titles GROUP BY lower(en) HAVING count(DISTINCT ar) > 1
                UNION ALL
                SELECT ar FROM _titles GROUP BY ar HAVING count(DISTINCT lower(en)) > 1) c;
            IF conflicts IS NOT NULL THEN
                RAISE EXCEPTION 'Free-text job titles with conflicting translations: %. Make the English / Arabic texts consistent, then rerun the migration.', conflicts;
            END IF;

            INSERT INTO lawms.job_titles (id, code, name_en, name_ar, is_system, sort_order, is_active, created_at_utc)
            SELECT gen_random_uuid(),
                   CASE WHEN count(*) OVER (PARTITION BY slug) = 1 THEN slug
                        ELSE left(slug, 44) || '_' || row_number() OVER (PARTITION BY slug ORDER BY en) END,
                   en, ar, false, 1000 + row_number() OVER (ORDER BY lower(en)), true, now() AT TIME ZONE 'utc'
              FROM (SELECT DISTINCT ON (lower(en)) en, ar,
                           left(CASE WHEN s ~ '^[a-z][a-z0-9_]+$' THEN s WHEN s = '' THEN 'title' ELSE 'title_' || s END, 48) AS slug
                      FROM (SELECT en, ar, btrim(regexp_replace(lower(en), '[^a-z0-9]+', '_', 'g'), '_') AS s FROM _titles) t
                     ORDER BY lower(en), ar) d;

            UPDATE lawms.users u
               SET job_title_id = jt.id
              FROM lawms.job_titles jt
             WHERE lower(jt.name_en) = lower(left(coalesce(nullif(btrim(u.job_title_en), ''), btrim(u.job_title_ar)), 150));
        END $$;
        """;

    private const string GrantNewPermissionsSql = """
        WITH grants(role_name, permission, grp, display_name) AS (VALUES
            ('admin',   'audit.configure',     'audit',        'Configure audit'),
            ('admin',   'audit.export',        'audit',        'Export audit log'),
            ('admin',   'job_titles.read',     'job_titles',   'View job titles'),
            ('admin',   'job_titles.manage',   'job_titles',   'Manage job titles and their roles'),
            ('admin',   'availability.manage', 'availability', 'Set other users availability'),
            ('manager', 'job_titles.read',     'job_titles',   'View job titles'),
            ('manager', 'availability.manage', 'availability', 'Set other users availability')),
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

        UPDATE lawms.roles
           SET name_en = 'Supervisor', name_ar = 'مشرف',
               description_en = 'Supervises work: assigns, reviews, extends and evaluates.',
               description_ar = 'يشرف على العمل: يسند ويراجع ويمدّد ويقيّم.'
         WHERE name = 'leader' AND is_system AND name_en = 'Team Leader';
        """;
}
