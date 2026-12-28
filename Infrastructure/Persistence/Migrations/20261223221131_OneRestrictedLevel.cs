using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261223221131_OneRestrictedLevel : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_work_items_confidentiality",
            schema: "lawms",
            table: "work_items");

        migrationBuilder.DropCheckConstraint(
            name: "ck_reports_effective_level",
            schema: "lawms",
            table: "reports");

        migrationBuilder.DropCheckConstraint(
            name: "ck_reports_level",
            schema: "lawms",
            table: "reports");

        migrationBuilder.DropCheckConstraint(
            name: "ck_report_approval_history_action",
            schema: "lawms",
            table: "report_approval_history");

        migrationBuilder.DropCheckConstraint(
            name: "ck_kpi_facts_level",
            schema: "lawms",
            table: "kpi_facts");

        migrationBuilder.Sql(MergeLevelsSql);

        migrationBuilder.AddCheckConstraint(
            name: "ck_work_items_confidentiality",
            schema: "lawms",
            table: "work_items",
            sql: "confidentiality IN ('internal','restricted')");

        migrationBuilder.AddCheckConstraint(
            name: "ck_reports_effective_level",
            schema: "lawms",
            table: "reports",
            sql: "effective_level IN ('internal','restricted')");

        migrationBuilder.AddCheckConstraint(
            name: "ck_reports_level",
            schema: "lawms",
            table: "reports",
            sql: "level IN ('internal','restricted')");

        migrationBuilder.AddCheckConstraint(
            name: "ck_report_approval_history_action",
            schema: "lawms",
            table: "report_approval_history",
            sql: "action IN ('submitted','approved','returned','recalled','approver_changed','finalised','approved_by_default')");

        migrationBuilder.AddCheckConstraint(
            name: "ck_kpi_facts_level",
            schema: "lawms",
            table: "kpi_facts",
            sql: "level IN ('internal','restricted')");

        migrationBuilder.Sql(RetitleSql);
        migrationBuilder.Sql(GiveFullAccessSql);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(TakeFullAccessSql);

        migrationBuilder.DropCheckConstraint(
            name: "ck_work_items_confidentiality",
            schema: "lawms",
            table: "work_items");

        migrationBuilder.DropCheckConstraint(
            name: "ck_reports_effective_level",
            schema: "lawms",
            table: "reports");

        migrationBuilder.DropCheckConstraint(
            name: "ck_reports_level",
            schema: "lawms",
            table: "reports");

        migrationBuilder.DropCheckConstraint(
            name: "ck_report_approval_history_action",
            schema: "lawms",
            table: "report_approval_history");

        migrationBuilder.DropCheckConstraint(
            name: "ck_kpi_facts_level",
            schema: "lawms",
            table: "kpi_facts");

        migrationBuilder.AddCheckConstraint(
            name: "ck_work_items_confidentiality",
            schema: "lawms",
            table: "work_items",
            sql: "confidentiality IN ('internal','confidential','restricted')");

        migrationBuilder.AddCheckConstraint(
            name: "ck_reports_effective_level",
            schema: "lawms",
            table: "reports",
            sql: "effective_level IN ('internal','confidential','restricted')");

        migrationBuilder.AddCheckConstraint(
            name: "ck_reports_level",
            schema: "lawms",
            table: "reports",
            sql: "level IN ('internal','confidential','restricted')");

        migrationBuilder.AddCheckConstraint(
            name: "ck_report_approval_history_action",
            schema: "lawms",
            table: "report_approval_history",
            sql: "action IN ('submitted','approved','returned','recalled','approver_changed','finalised')");

        migrationBuilder.AddCheckConstraint(
            name: "ck_kpi_facts_level",
            schema: "lawms",
            table: "kpi_facts",
            sql: "level IN ('internal','confidential','restricted')");
    }

    /// <summary>"Confidential" becomes "restricted": the same rule, one name. Routings and letters in the KPI facts too.</summary>
    private const string MergeLevelsSql = """
        UPDATE lawms.work_items SET confidentiality = 'restricted' WHERE confidentiality = 'confidential';
        UPDATE lawms.reports SET level = 'restricted' WHERE level = 'confidential';
        UPDATE lawms.reports SET effective_level = 'restricted' WHERE effective_level = 'confidential';
        UPDATE lawms.kpi_facts SET level = 'restricted' WHERE level = 'confidential';
        UPDATE lawms.deleted_records SET confidentiality = 'restricted' WHERE confidentiality = 'confidential';
        """;

    /// <summary>Open reminders say "restricted". Notifications already sent stay as they were.</summary>
    private const string RetitleSql = """
        UPDATE lawms.pending_actions
           SET title_en = replace(replace(title_en, 'Confidential ', 'Restricted '), 'confidential ', 'restricted '),
               title_ar = replace(replace(replace(replace(replace(title_ar, 'موضوع عمل سري', 'موضوع عمل مقيد'), 'مهمة سرية', 'مهمة مقيدة'),
                   'تقرير سري', 'تقرير مقيد'), 'مراسلة سرية', 'مراسلة مقيدة'), 'موعد نظامي سري', 'موعد نظامي مقيد')
         WHERE resolved_at_utc IS NULL
           AND title_en ~ '(^|: )[Cc]onfidential (work item|task|report|letter) |^Verify a confidential legal date';
        """;

    /// <summary>The department manager opens every restricted record (feature 11, 09 §3). Managers sign in again to get it.</summary>
    private const string GiveFullAccessSql = """
        INSERT INTO lawms.role_claims (role_id, claim_type, claim_value, "group", display_name, description)
        SELECT r.id, 'permissions', 'records.full_access', 'records', 'Open every restricted record', NULL
          FROM lawms.roles r WHERE r.name = 'manager' AND r.is_system
        ON CONFLICT (role_id, claim_type, claim_value) DO NOTHING;

        UPDATE lawms.users u
           SET security_stamp = replace(gen_random_uuid()::text, '-', ''), concurrency_stamp = replace(gen_random_uuid()::text, '-', '')
         WHERE EXISTS (SELECT 1 FROM lawms.user_roles ur JOIN lawms.roles r ON r.id = ur.role_id
                        WHERE ur.user_id = u.id AND r.name = 'manager' AND r.is_system);

        UPDATE lawms.roles
           SET description_en = 'Runs the department; final approver. Opens every record, and their own work needs no approval.',
               description_ar = 'يدير الإدارة، وهو المعتمِد النهائي. يطّلع على كل السجلات، ولا يحتاج عمله إلى اعتماد.'
         WHERE name = 'manager' AND is_system AND description_en = 'Runs the department; final approver. Sees confidential work only when assigned to it.';
        """;

    /// <summary>Records stay restricted: which ones were confidential is not kept.</summary>
    private const string TakeFullAccessSql = """
        UPDATE lawms.report_approval_history SET action = 'finalised' WHERE action = 'approved_by_default';

        UPDATE lawms.users u
           SET security_stamp = replace(gen_random_uuid()::text, '-', ''), concurrency_stamp = replace(gen_random_uuid()::text, '-', '')
         WHERE EXISTS (SELECT 1 FROM lawms.user_roles ur JOIN lawms.role_claims c ON c.role_id = ur.role_id
                        WHERE ur.user_id = u.id AND c.claim_type = 'permissions' AND c.claim_value = 'records.full_access');
        DELETE FROM lawms.role_claims WHERE claim_type = 'permissions' AND claim_value = 'records.full_access';

        UPDATE lawms.roles
           SET description_en = 'Runs the department; final approver. Sees confidential work only when assigned to it.',
               description_ar = 'يدير الإدارة، وهو المعتمِد النهائي. لا يطّلع على العمل السري إلا إذا أُسند إليه.'
         WHERE name = 'manager' AND is_system AND description_en = 'Runs the department; final approver. Opens every record, and their own work needs no approval.';
        """;
}
