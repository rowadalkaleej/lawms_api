namespace Domain.Constants;

public sealed record PermissionDefinition(string Key, string Group, string NameEn, string NameAr);

public sealed record PermissionGroupDefinition(string Key, string NameEn, string NameAr, IReadOnlyList<PermissionDefinition> Permissions);

/// <summary>Bilingual labels for every permission, grouped for the Roles &amp; Permissions matrix.</summary>
public static class PermissionCatalog
{
    private static PermissionGroupDefinition G(string key, string en, string ar, params (string Key, string En, string Ar)[] items) =>
        new(key, en, ar, [.. items.Select(i => new PermissionDefinition(i.Key, key, i.En, i.Ar))]);

    public static IReadOnlyList<PermissionGroupDefinition> Groups { get; } =
    [
        G("users", "Users", "المستخدمون",
            (Permissions.Users.Read, "View users", "عرض المستخدمين"),
            (Permissions.Users.Create, "Create users", "إنشاء مستخدمين"),
            (Permissions.Users.Update, "Edit users", "تعديل المستخدمين"),
            (Permissions.Users.SetActive, "Activate / deactivate users", "تفعيل وإيقاف المستخدمين"),
            (Permissions.Users.Unlock, "Unlock users", "فك قفل المستخدمين"),
            (Permissions.Users.ResetPassword, "Reset user passwords", "إعادة تعيين كلمات المرور")),
        G("roles", "Roles", "الأدوار",
            (Permissions.Roles.Read, "View roles", "عرض الأدوار"),
            (Permissions.Roles.Create, "Create roles", "إنشاء الأدوار"),
            (Permissions.Roles.Update, "Edit roles", "تعديل الأدوار"),
            (Permissions.Roles.Delete, "Delete roles", "حذف الأدوار"),
            (Permissions.Roles.AssignToUser, "Assign roles to users", "إسناد الأدوار للمستخدمين"),
            (Permissions.Roles.RemoveFromUser, "Remove roles from users", "سحب الأدوار من المستخدمين")),
        G("permissions", "Permissions", "الصلاحيات",
            (Permissions.PermissionsAdmin.Read, "View permissions", "عرض الصلاحيات"),
            (Permissions.PermissionsAdmin.AssignToRole, "Grant permission to role", "منح صلاحية لدور"),
            (Permissions.PermissionsAdmin.RemoveFromRole, "Remove permission from role", "سحب صلاحية من دور"),
            (Permissions.PermissionsAdmin.Grant, "Grant user override", "منح استثناء لمستخدم"),
            (Permissions.PermissionsAdmin.Deny, "Deny user override", "حجب صلاحية عن مستخدم"),
            (Permissions.PermissionsAdmin.Revoke, "Remove user override", "إلغاء استثناء مستخدم")),
        G("audit", "Audit", "التدقيق",
            (Permissions.Audit.Read, "Audit history", "سجل التدقيق"),
            (Permissions.Audit.ViewOwn, "My activity", "نشاطي"),
            (Permissions.Audit.Configure, "Configure audit", "إعدادات التدقيق"),
            (Permissions.Audit.Export, "Export audit log", "تصدير سجل التدقيق")),
        G("job_titles", "Job titles", "المسميات الوظيفية",
            (Permissions.JobTitles.Read, "View job titles", "عرض المسميات الوظيفية"),
            (Permissions.JobTitles.Manage, "Manage job titles and their roles", "إدارة المسميات الوظيفية وأدوارها")),
        G("availability", "Availability", "التوفر",
            (Permissions.Availability.Manage, "Set other users' availability", "تحديد توفر المستخدمين")),
        G("work_items", "Work items", "موضوعات العمل",
            (Permissions.WorkItems.Read, "View work items", "عرض موضوعات العمل"),
            (Permissions.WorkItems.Create, "Create work items", "إنشاء موضوعات العمل"),
            (Permissions.WorkItems.Transfer, "Transfer ownership", "نقل الملكية"),
            (Permissions.WorkItems.CloseWithoutApproval, "Close without approval", "الإغلاق دون اعتماد"),
            (Permissions.WorkItems.Manage, "Manage any work item", "إدارة أي موضوع عمل"),
            (Permissions.WorkItems.Archive, "Archive and restore work items", "أرشفة موضوعات العمل واستعادتها"),
            (Permissions.WorkItems.Delete, "Permanently delete archived work items", "الحذف النهائي لموضوعات العمل المؤرشفة")),
        G("tasks", "Tasks", "المهام",
            (Permissions.Tasks.Read, "View tasks, board and calendar", "عرض المهام واللوحة والتقويم"),
            (Permissions.Tasks.ReadAll, "View everyone's tasks", "عرض مهام الجميع"),
            (Permissions.Tasks.Create, "Create tasks", "إنشاء المهام"),
            (Permissions.Tasks.Assign, "Assign and reassign tasks", "إسناد المهام وإعادة إسنادها"),
            (Permissions.Tasks.ExtendDeadline, "Extend deadlines", "تمديد المواعيد"),
            (Permissions.Tasks.Evaluate, "Evaluate work quality", "تقييم جودة العمل"),
            (Permissions.Tasks.Archive, "Archive and restore standalone tasks", "أرشفة المهام المستقلة واستعادتها"),
            (Permissions.Tasks.Delete, "Permanently delete archived standalone tasks", "الحذف النهائي للمهام المستقلة المؤرشفة")),
        G("inbox", "Inbox", "صندوق الوارد",
            (Permissions.Inbox.Read, "View inbox", "عرض صندوق الوارد")),
        G("reviews", "Reviews", "المراجعات",
            (Permissions.Reviews.Perform, "Review submitted work", "مراجعة الأعمال المقدمة")),
        G("approvals", "Approvals", "الاعتمادات",
            (Permissions.Approvals.Perform, "Approve submitted work", "اعتماد الأعمال المقدمة")),
        G("reports", "Reports", "التقارير",
            (Permissions.Reports.Read, "View reports", "عرض التقارير"),
            (Permissions.Reports.Issue, "Issue approved reports", "إصدار التقارير المعتمدة")),
        G("correspondence", "Correspondence", "المراسلات",
            (Permissions.Correspondence.Read, "View correspondence", "عرض المراسلات")),
        G("documents", "Documents", "المستندات",
            (Permissions.Documents.Read, "View documents", "عرض المستندات"),
            (Permissions.Documents.LegalHold, "Place / release legal hold", "وضع الحجز النظامي ورفعه")),
        G("records", "Records", "السجلات",
            (Permissions.Records.ViewConfidential, "View confidential records", "الاطلاع على السجلات السرية")),
        G("dashboard", "Department dashboard", "لوحة الإدارة",
            (Permissions.Dashboard.View, "Department dashboard", "لوحة الإدارة")),
        G("management_reports", "Management reports", "تقارير الإدارة",
            (Permissions.ManagementReports.View, "Management reports", "تقارير الإدارة")),
        G("workload", "Workload", "عبء العمل",
            (Permissions.Workload.View, "Team workload", "عبء عمل الفريق")),
        G("performance", "Performance", "الأداء",
            (Permissions.Performance.ViewTeam, "Team performance", "أداء الفريق")),
        G("report_templates", "Report templates", "قوالب التقارير",
            (Permissions.ReportTemplates.Manage, "Manage report templates", "إدارة قوالب التقارير")),
        G("configuration", "Configuration", "الإعدادات",
            (Permissions.Configuration.Manage, "Configuration", "الإعدادات")),
        G("notifications", "Notifications", "الإشعارات",
            (Permissions.Notifications.Configure, "Manage notification settings", "إدارة إعدادات الإشعارات"),
            (Permissions.Notifications.ManageUserPreferences, "Manage users' notification preferences", "إدارة تفضيلات إشعارات المستخدمين"),
            (Permissions.Notifications.ViewDeliveries, "View email delivery log", "عرض سجل إرسال البريد")),
    ];

    public static IReadOnlyDictionary<string, PermissionDefinition> ByKey { get; } =
        Groups.SelectMany(g => g.Permissions).ToDictionary(p => p.Key, StringComparer.Ordinal);
}
