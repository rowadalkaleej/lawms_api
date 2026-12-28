using P = Domain.Constants.Permissions;

namespace Domain.Constants;

/// <summary>
/// The 7 default roles and their default permissions (03-design §2 and §5). Created at application
/// startup when missing; after that, administrators change permissions from the matrix and those
/// changes are kept. Users are never seeded.
/// </summary>
public static class DefaultRoles
{
    public const string Admin = "admin";
    public const string Manager = "manager";
    public const string Leader = "leader";
    public const string Employee = "employee";
    public const string Reviewer = "reviewer";
    public const string Approver = "approver";
    public const string Viewer = "viewer";

    public sealed record Definition(
        string Name, string NameEn, string NameAr, string DescriptionEn, string DescriptionAr, int SortOrder,
        IReadOnlyList<string> Permissions);

    /// <summary>Every role can open the business modules (Q3) and see its own activity.</summary>
    private static readonly string[] Common =
    [
        P.Audit.ViewOwn,
        P.WorkItems.Read, P.Tasks.Read, P.Inbox.Read, P.Reports.Read, P.Correspondence.Read, P.Documents.Read,
    ];

    public static IReadOnlyList<Definition> All { get; } =
    [
        new(Admin, "System Administrator", "مدير النظام",
            "Users, roles, configuration, templates and audit. No legal-work permissions.",
            "المستخدمون والأدوار والإعدادات والقوالب وسجل التدقيق، دون صلاحيات العمل القانوني.", 10,
            [
                .. Common,
                P.Users.Read, P.Users.Create, P.Users.Update, P.Users.SetActive, P.Users.Unlock, P.Users.ResetPassword,
                P.Roles.Read, P.Roles.Create, P.Roles.Update, P.Roles.Delete, P.Roles.AssignToUser, P.Roles.RemoveFromUser,
                P.PermissionsAdmin.Read, P.PermissionsAdmin.AssignToRole, P.PermissionsAdmin.RemoveFromRole,
                P.PermissionsAdmin.Grant, P.PermissionsAdmin.Deny, P.PermissionsAdmin.Revoke,
                P.Audit.Read, P.Audit.Configure, P.Audit.Export,
                P.JobTitles.Read, P.JobTitles.Manage, P.Availability.Manage,
                P.Dashboard.View, P.ManagementReports.View, P.ReportTemplates.Manage, P.Configuration.Manage,
                P.Notifications.Configure, P.Notifications.ManageUserPreferences, P.Notifications.ViewDeliveries,
            ]),
        new(Manager, "Department Manager", "مدير الإدارة",
            "Runs the department; final approver. Opens every record, and their own work needs no approval.",
            "يدير الإدارة، وهو المعتمِد النهائي. يطّلع على كل السجلات، ولا يحتاج عمله إلى اعتماد.", 20,
            [
                .. Common,
                P.Records.FullAccess,
                P.Users.Read, P.Roles.Read, P.PermissionsAdmin.Read, P.Audit.Read,
                P.JobTitles.Read, P.Availability.Manage,
                P.WorkItems.Create, P.WorkItems.Transfer, P.WorkItems.CloseWithoutApproval,
                P.WorkItems.Manage, P.WorkItems.Archive, P.WorkItems.Delete,
                P.Tasks.Create, P.Tasks.Assign, P.Tasks.ExtendDeadline, P.Tasks.Evaluate, P.Tasks.ReadAll,
                P.Tasks.Archive, P.Tasks.Delete,
                P.Reviews.Perform, P.Approvals.Perform, P.Reports.Issue, P.Documents.LegalHold,
                P.Reports.Create, P.Reports.Manage, P.Reports.Archive, P.Reports.Delete,
                P.Correspondence.Create, P.Correspondence.Manage,
                P.Documents.Create, P.Documents.Manage, P.Documents.Delete,
                P.Dashboard.View, P.ManagementReports.View, P.Workload.View, P.Performance.ViewTeam, P.ReportTemplates.Manage,
            ]),
        new(Leader, "Supervisor", "مشرف",
            "Supervises work: assigns, reviews, extends and evaluates.",
            "يشرف على العمل: يسند ويراجع ويمدّد ويقيّم.", 30,
            [
                .. Common,
                P.WorkItems.Create, P.WorkItems.Transfer, P.WorkItems.Manage, P.WorkItems.Archive,
                P.Tasks.Create, P.Tasks.Assign, P.Tasks.ExtendDeadline, P.Tasks.Evaluate,
                P.Tasks.ReadAll, P.Tasks.Archive,
                P.Reviews.Perform,
                P.Reports.Create, P.Reports.Manage, P.Reports.Archive,
                P.Correspondence.Create, P.Correspondence.Manage,
                P.Documents.Create, P.Documents.Manage,
                P.Dashboard.View, P.ManagementReports.View, P.Workload.View, P.Performance.ViewTeam, P.ReportTemplates.Manage,
            ]),
        new(Employee, "Employee", "موظف", "Does the legal work.", "ينفّذ العمل القانوني.", 40,
            [.. Common, P.WorkItems.Create, P.Tasks.Create, P.Reports.Create, P.Correspondence.Create, P.Documents.Create]),
        new(Reviewer, "Authorized Reviewer", "مراجع معتمد",
            "Stage-1 reviewer of submitted work.", "مراجع المرحلة الأولى للأعمال المقدّمة.", 50,
            [.. Common, P.Tasks.Evaluate, P.Reviews.Perform]),
        new(Approver, "Authorized Approver", "معتمِد مفوض",
            "Final approval authority.", "صاحب صلاحية الاعتماد النهائي.", 60,
            [.. Common, P.Approvals.Perform]),
        new(Viewer, "Authorized Viewer", "مطّلع مفوض",
            "Read-only dashboards for executives.", "لوحات للاطلاع فقط للقيادات.", 70,
            [.. Common, P.Dashboard.View, P.ManagementReports.View]),
    ];
}
