using System.Reflection;

namespace Domain.Constants;

/// <summary>
/// The permission catalog: the only values code may check. Convention from the reference:
/// claim type <c>permissions</c>, value <c>&lt;module&gt;.&lt;action&gt;</c> in snake case.
/// Labels live in <see cref="PermissionCatalog"/>. Roles and the role × permission matrix are data
/// (nothing is seeded, see docs 03-design §5).
/// </summary>
public static class Permissions
{
    public const string ClaimType = CustomClaimTypes.Permission;

    /// <summary>Feature 11, 09 §3: held by the system role manager only. It can't be given or taken with the permission screens.</summary>
    public static class Records
    {
        public const string FullAccess = "records.full_access";
    }

    /// <summary>Permissions that belong to a system role and never change hands (FA3).</summary>
    public static bool IsProtected(string permission) => permission == Records.FullAccess;

    public static class Users
    {
        public const string Read = "users.read";
        public const string Create = "users.create";
        public const string Update = "users.update";
        public const string SetActive = "users.set_active";
        public const string Unlock = "users.unlock";
        public const string ResetPassword = "users.reset_password";
    }

    public static class Roles
    {
        public const string Read = "roles.read";
        public const string Create = "roles.create";
        public const string Update = "roles.update";
        public const string Delete = "roles.delete";
        public const string AssignToUser = "roles.assign_to_user";
        public const string RemoveFromUser = "roles.remove_from_user";
    }

    public static class PermissionsAdmin
    {
        public const string Read = "permissions.read";
        public const string AssignToRole = "permissions.assign_to_role";
        public const string RemoveFromRole = "permissions.remove_from_role";
        public const string Grant = "permissions.grant";
        public const string Deny = "permissions.deny";
        public const string Revoke = "permissions.revoke";
    }

    public static class Audit
    {
        public const string Read = "audit.read";
        public const string ViewOwn = "audit.view_own";
        public const string Configure = "audit.configure";
        public const string Export = "audit.export";
    }

    public static class JobTitles
    {
        public const string Read = "job_titles.read";
        public const string Manage = "job_titles.manage";
    }

    public static class Availability
    {
        public const string Manage = "availability.manage";
    }

    public static class WorkItems
    {
        public const string Read = "work_items.read";
        public const string Create = "work_items.create";
        public const string Transfer = "work_items.transfer";
        public const string CloseWithoutApproval = "work_items.close_without_approval";
        public const string Manage = "work_items.manage";
        public const string Archive = "work_items.archive";
        public const string Delete = "work_items.delete";
    }

    public static class Tasks
    {
        public const string Read = "tasks.read";
        public const string ReadAll = "tasks.read_all";
        public const string Create = "tasks.create";
        public const string Assign = "tasks.assign";
        public const string ExtendDeadline = "tasks.extend_deadline";
        public const string Evaluate = "tasks.evaluate";
        public const string Archive = "tasks.archive";
        public const string Delete = "tasks.delete";
    }

    public static class Inbox
    {
        public const string Read = "inbox.read";
    }

    public static class Reviews
    {
        public const string Perform = "reviews.perform";
    }

    public static class Approvals
    {
        public const string Perform = "approvals.perform";
    }

    public static class Reports
    {
        public const string Read = "reports.read";
        public const string Issue = "reports.issue";

        /// <summary>Feature 09 (Q4): create reports (become the author).</summary>
        public const string Create = "reports.create";

        /// <summary>Feature 09 (Q4): act as author on any report one can see.</summary>
        public const string Manage = "reports.manage";

        /// <summary>Feature 09 (Q30): archive / restore issued or cancelled reports.</summary>
        public const string Archive = "reports.archive";

        /// <summary>Feature 09 (Q30): permanently delete archived reports.</summary>
        public const string Delete = "reports.delete";
    }

    public static class Correspondence
    {
        public const string Read = "correspondence.read";

        /// <summary>Feature 10 (Q4): register letters and replies; can be the responsible person.</summary>
        public const string Create = "correspondence.create";

        /// <summary>Feature 10 (Q4): act as the responsible person on any letter one can see; reopen, reassign, archive.</summary>
        public const string Manage = "correspondence.manage";
    }

    public static class Documents
    {
        public const string Read = "documents.read";

        /// <summary>Feature 11 (Q6): add documents; also needed to edit one and to add versions.</summary>
        public const string Create = "documents.create";

        /// <summary>Feature 11 (Q6): be an editor of any document one can see; archive and restore.</summary>
        public const string Manage = "documents.manage";

        /// <summary>Feature 11 (Q4): permanently delete archived documents.</summary>
        public const string Delete = "documents.delete";

        public const string LegalHold = "documents.legal_hold";
    }

    public static class Dashboard
    {
        public const string View = "dashboard.view";
    }

    public static class ManagementReports
    {
        public const string View = "management_reports.view";
    }

    public static class Workload
    {
        public const string View = "workload.view";
    }

    public static class Performance
    {
        public const string ViewTeam = "performance.view_team";
    }

    public static class ReportTemplates
    {
        public const string Manage = "report_templates.manage";
    }

    public static class Configuration
    {
        public const string Manage = "configuration.manage";
    }

    /// <summary>Feature 04: notification settings, other users' preferences, email delivery log.</summary>
    public static class Notifications
    {
        public const string Configure = "notifications.configure";
        public const string ManageUserPreferences = "notifications.manage_user_preferences";
        public const string ViewDeliveries = "notifications.view_deliveries";
    }

    /// <summary>Every permission key declared above.</summary>
    public static IReadOnlyList<string> All { get; } = typeof(Permissions)
        .GetNestedTypes(BindingFlags.Public | BindingFlags.Static)
        .SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.Static))
        .Where(f => f is { IsLiteral: true, IsInitOnly: false } && f.FieldType == typeof(string))
        .Select(f => (string)f.GetRawConstantValue()!)
        .ToArray();

    private static readonly HashSet<string> AllSet = new(All, StringComparer.Ordinal);

    public static bool Exists(string permission) => AllSet.Contains(permission);
}
