using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261223211424_AssignedOnly : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_kpi_facts_kind",
            schema: "lawms",
            table: "kpi_facts");

        migrationBuilder.DropCheckConstraint(
            name: "ck_kpi_facts_subject_kind",
            schema: "lawms",
            table: "kpi_facts");

        migrationBuilder.DropColumn(
            name: "restricted_view_audit_minutes",
            schema: "lawms",
            table: "work_item_settings");

        migrationBuilder.AddCheckConstraint(
            name: "ck_kpi_facts_kind",
            schema: "lawms",
            table: "kpi_facts",
            sql: "kind IN ('task_assigned','task_finished','review_decided','routing_finished','work_item_finished','task_evaluated','report_submitted','report_decided','letter_started','letter_answered','letter_approved','letter_sent','letter_deadline_changed','letter_reopened')");

        migrationBuilder.AddCheckConstraint(
            name: "ck_kpi_facts_subject_kind",
            schema: "lawms",
            table: "kpi_facts",
            sql: "subject_kind IN ('task','routing','work_item','report','correspondence')");

        migrationBuilder.Sql(KeepOpenWorkAssignedSql);
        migrationBuilder.Sql(HideLetterSubjectsSql);
        migrationBuilder.Sql(RemovePermissionSql);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(RestorePermissionSql);

        migrationBuilder.DropCheckConstraint(
            name: "ck_kpi_facts_kind",
            schema: "lawms",
            table: "kpi_facts");

        migrationBuilder.DropCheckConstraint(
            name: "ck_kpi_facts_subject_kind",
            schema: "lawms",
            table: "kpi_facts");

        migrationBuilder.AddColumn<int>(
            name: "restricted_view_audit_minutes",
            schema: "lawms",
            table: "work_item_settings",
            type: "integer",
            nullable: false,
            defaultValue: 10);

        migrationBuilder.AddCheckConstraint(
            name: "ck_kpi_facts_kind",
            schema: "lawms",
            table: "kpi_facts",
            sql: "kind IN ('task_assigned','task_finished','review_decided','routing_finished','work_item_finished','task_evaluated','report_submitted','report_decided')");

        migrationBuilder.AddCheckConstraint(
            name: "ck_kpi_facts_subject_kind",
            schema: "lawms",
            table: "kpi_facts",
            sql: "subject_kind IN ('task','routing','work_item','report')");
    }

    /// <summary>
    /// People with an open step on a confidential / restricted record could reach it through the permission. They join its people
    /// before the permission goes, so no work is stuck.
    /// </summary>
    private const string KeepOpenWorkAssignedSql = """
        INSERT INTO lawms.work_item_people (work_item_id, user_id, role, added_by_id, added_at_utc)
        SELECT DISTINCT x.work_item_id, x.user_id, 'member', w.owner_id, now()
          FROM (SELECT c.work_item_id, c.approver_id AS user_id FROM lawms.work_item_closure_requests c WHERE c.status = 'pending'
                UNION SELECT t.work_item_id, t.assignee_id FROM lawms.tasks t
                       WHERE t.status NOT IN ('done','cancelled') AND t.archived_at_utc IS NULL
                UNION SELECT t.work_item_id, r.user_id FROM lawms.task_reviewers r JOIN lawms.tasks t ON t.id = r.task_id
                       WHERE t.status NOT IN ('done','cancelled') AND t.archived_at_utc IS NULL
                UNION SELECT r.work_item_id, r.to_user_id FROM lawms.routings r WHERE r.status IN ('received','in_action')
                UNION SELECT r.work_item_id, r.author_id FROM lawms.reports r
                       WHERE r.status IN ('draft','in_approval') AND r.archived_at_utc IS NULL
                UNION SELECT r.work_item_id, s.approver_id FROM lawms.report_approval_steps s JOIN lawms.reports r ON r.id = s.report_id
                       WHERE r.status = 'in_approval' AND r.archived_at_utc IS NULL
                UNION SELECT l.work_item_id, l.responsible_id FROM lawms.correspondence l
                       WHERE l.status IN ('registered','in_progress','draft','in_approval','approved') AND l.archived_at_utc IS NULL
                UNION SELECT l.work_item_id, l.approver_id FROM lawms.correspondence l
                       WHERE l.status = 'in_approval' AND l.archived_at_utc IS NULL) x
          JOIN lawms.work_items w ON w.id = x.work_item_id AND w.confidentiality <> 'internal' AND w.archived_at_utc IS NULL
         WHERE x.user_id IS NOT NULL
        ON CONFLICT (work_item_id, user_id) DO NOTHING;

        INSERT INTO lawms.report_people (report_id, user_id, role, added_by_id, added_at_utc)
        SELECT DISTINCT r.id, s.approver_id, 'reader', r.author_id, now()
          FROM lawms.report_approval_steps s JOIN lawms.reports r ON r.id = s.report_id
         WHERE r.status = 'in_approval' AND r.archived_at_utc IS NULL AND s.approver_id IS NOT NULL
        ON CONFLICT (report_id, user_id) DO NOTHING;
        """;

    /// <summary>Every letter is at least confidential: its subject leaves reminders, notifications and email titles.</summary>
    private const string HideLetterSubjectsSql = """
        UPDATE lawms.pending_actions p
           SET title_en = 'Confidential letter ' || l.reference, title_ar = 'مراسلة سرية ' || l.reference
          FROM lawms.correspondence l
         WHERE p.kind LIKE 'correspondence.%' AND p.subject_id = l.id::text;

        UPDATE lawms.pending_actions p
           SET title_en = left(p.title_en, position(l.reference || ' · ' IN p.title_en) - 1) || 'confidential letter ' || l.reference,
               title_ar = left(p.title_ar, position(l.reference || ' · ' IN p.title_ar) - 1) || 'مراسلة سرية ' || l.reference
          FROM lawms.routings r JOIN lawms.correspondence l ON l.id = r.subject_id
         WHERE r.subject_kind = 'correspondence' AND p.kind LIKE 'routing.%' AND p.subject_id = r.id::text
           AND position(l.reference || ' · ' IN p.title_en) > 0 AND position(l.reference || ' · ' IN p.title_ar) > 0;

        UPDATE lawms.notifications n
           SET title = replace(n.title, ' · ' || l.subject, ''), body = replace(n.body, ' · ' || l.subject, '')
          FROM lawms.correspondence l
         WHERE position(l.reference || ' · ' IN n.title || ' ' || coalesce(n.body, '')) > 0;

        UPDATE lawms.email_deliveries e
           SET subject = replace(e.subject, ' · ' || l.subject, '')
          FROM lawms.correspondence l
         WHERE position(l.reference || ' · ' IN e.subject) > 0;

        UPDATE lawms.kpi_facts f SET level = 'confidential'
          FROM lawms.routings r
         WHERE f.subject_kind = 'routing' AND f.subject_id = r.id AND r.subject_kind = 'correspondence' AND f.level = 'internal';
        """;

    /// <summary>No permission opens confidential records any more. People who had it sign in again.</summary>
    private const string RemovePermissionSql = """
        WITH roles_changed AS (
            DELETE FROM lawms.role_claims WHERE claim_type = 'permissions' AND claim_value = 'records.view_confidential' RETURNING role_id),
        overrides AS (
            DELETE FROM lawms.user_permission_overrides WHERE permission = 'records.view_confidential' RETURNING user_id)
        UPDATE lawms.users u
           SET security_stamp = replace(gen_random_uuid()::text, '-', ''), concurrency_stamp = replace(gen_random_uuid()::text, '-', '')
         WHERE u.id IN (SELECT user_id FROM overrides)
            OR EXISTS (SELECT 1 FROM lawms.user_roles ur WHERE ur.user_id = u.id AND ur.role_id IN (SELECT role_id FROM roles_changed));

        UPDATE lawms.roles
           SET description_en = 'Runs the department; final approver. Sees confidential work only when assigned to it.',
               description_ar = 'يدير الإدارة، وهو المعتمِد النهائي. لا يطّلع على العمل السري إلا إذا أُسند إليه.'
         WHERE name = 'manager' AND is_system AND description_en = 'Runs the department; final approver; sees everything not restricted.';
        """;

    /// <summary>Gives the permission back to the system roles that had it. Custom roles and overrides can't be restored.</summary>
    private const string RestorePermissionSql = """
        DELETE FROM lawms.kpi_facts WHERE subject_kind = 'correspondence' OR kind LIKE 'letter_%';
        INSERT INTO lawms.role_claims (role_id, claim_type, claim_value, "group", display_name, description)
        SELECT r.id, 'permissions', 'records.view_confidential', 'records', 'View confidential records', NULL
          FROM lawms.roles r WHERE r.name IN ('manager','leader') AND r.is_system
        ON CONFLICT (role_id, claim_type, claim_value) DO NOTHING;
        """;
}
