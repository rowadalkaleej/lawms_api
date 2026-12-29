namespace Domain.Constants;

/// <summary>Describes one audit event: module, labels, whether it is locked on (security) and critical.</summary>
public sealed record AuditEventDefinition(
    AuditAction Action, string Module, string NameEn, string NameAr, bool IsSecurity, bool IsCritical);

/// <summary>
/// Every <see cref="AuditAction"/> with its module and flags (feature 03, 03-design §7.1). Security events are
/// always written and their retention has a higher minimum; critical events alert administrators by default.
/// </summary>
public static class AuditEventCatalog
{
    public const int DefaultRetentionDays = 1825;
    public const int MinimumRetentionDays = 365;
    public const int MinimumSecurityRetentionDays = 730;

    private static AuditEventDefinition S(AuditAction a, string module, string en, string ar, bool critical = false) =>
        new(a, module, en, ar, IsSecurity: true, IsCritical: critical);

    private static AuditEventDefinition N(AuditAction a, string module, string en, string ar) =>
        new(a, module, en, ar, IsSecurity: false, IsCritical: false);

    public static IReadOnlyList<AuditEventDefinition> All { get; } =
    [
        S(AuditAction.LoginSucceeded, AuditModules.Identity, "Signed in", "تسجيل دخول"),
        S(AuditAction.LoginFailed, AuditModules.Identity, "Sign-in failed", "فشل تسجيل الدخول"),
        S(AuditAction.LockedOut, AuditModules.Identity, "Account locked", "قفل الحساب", critical: true),
        N(AuditAction.TokenRefreshed, AuditModules.Identity, "Session refreshed", "تجديد الجلسة"),
        S(AuditAction.TokenRefreshedGrace, AuditModules.Identity, "Session refreshed after a lost answer", "تجديد الجلسة بعد فقد الرد"),
        S(AuditAction.RefreshTokenReused, AuditModules.Identity, "Refresh token reused", "إعادة استخدام رمز التجديد", critical: true),
        N(AuditAction.Logout, AuditModules.Identity, "Signed out", "تسجيل خروج"),
        S(AuditAction.LogoutEverywhere, AuditModules.Identity, "Signed out everywhere", "تسجيل الخروج من كل الأجهزة"),
        S(AuditAction.SessionRevoked, AuditModules.Identity, "Session ended", "إنهاء جلسة"),
        S(AuditAction.SessionLimitRevoked, AuditModules.Identity, "Session ended by limit", "إنهاء جلسة لتجاوز الحد"),
        S(AuditAction.CsrfRejected, AuditModules.Identity, "Cross-site request rejected", "رفض طلب من موقع آخر"),
        S(AuditAction.PasswordChanged, AuditModules.Identity, "Password changed", "تغيير كلمة المرور"),
        S(AuditAction.PasswordResetRequested, AuditModules.Identity, "Password reset requested", "طلب إعادة تعيين كلمة المرور"),
        S(AuditAction.PasswordReset, AuditModules.Identity, "Password reset", "إعادة تعيين كلمة المرور"),
        S(AuditAction.PasswordResetByAdmin, AuditModules.Identity, "Password reset by administrator", "إعادة تعيين كلمة المرور من المدير"),
        S(AuditAction.UserCreated, AuditModules.Identity, "User created", "إنشاء مستخدم"),
        N(AuditAction.UserUpdated, AuditModules.Identity, "User updated", "تعديل مستخدم"),
        S(AuditAction.UserActivated, AuditModules.Identity, "User activated", "تفعيل مستخدم"),
        S(AuditAction.UserDeactivated, AuditModules.Identity, "User deactivated", "إيقاف مستخدم"),
        S(AuditAction.UserUnlocked, AuditModules.Identity, "User unlocked", "فك قفل مستخدم"),
        S(AuditAction.RolesChanged, AuditModules.Identity, "User roles changed", "تغيير أدوار مستخدم"),
        S(AuditAction.RoleCreated, AuditModules.Identity, "Role created", "إنشاء دور"),
        S(AuditAction.RoleUpdated, AuditModules.Identity, "Role updated", "تعديل دور"),
        S(AuditAction.RoleDeleted, AuditModules.Identity, "Role deleted", "حذف دور"),
        S(AuditAction.PermissionGrantedToRole, AuditModules.Identity, "Permission granted to role", "منح صلاحية لدور"),
        S(AuditAction.PermissionRemovedFromRole, AuditModules.Identity, "Permission removed from role", "سحب صلاحية من دور"),
        S(AuditAction.OverrideGranted, AuditModules.Identity, "User permission granted", "منح استثناء لمستخدم"),
        S(AuditAction.OverrideDenied, AuditModules.Identity, "User permission denied", "حجب صلاحية عن مستخدم"),
        S(AuditAction.OverrideRevoked, AuditModules.Identity, "User permission exception removed", "إلغاء استثناء مستخدم"),
        N(AuditAction.ProfilePhotoChanged, AuditModules.Identity, "Profile picture changed", "تغيير الصورة الشخصية"),
        N(AuditAction.ProfilePhotoRemoved, AuditModules.Identity, "Profile picture removed", "إزالة الصورة الشخصية"),

        N(AuditAction.JobTitleCreated, AuditModules.JobTitles, "Job title created", "إنشاء مسمى وظيفي"),
        N(AuditAction.JobTitleUpdated, AuditModules.JobTitles, "Job title updated", "تعديل مسمى وظيفي"),
        N(AuditAction.JobTitleActivated, AuditModules.JobTitles, "Job title activated", "تفعيل مسمى وظيفي"),
        N(AuditAction.JobTitleDeactivated, AuditModules.JobTitles, "Job title deactivated", "إيقاف مسمى وظيفي"),
        S(AuditAction.JobTitleRolesChanged, AuditModules.JobTitles, "Job title roles changed", "تغيير أدوار مسمى وظيفي", critical: true),
        N(AuditAction.JobTitlesReordered, AuditModules.JobTitles, "Job titles reordered", "إعادة ترتيب المسميات الوظيفية"),
        S(AuditAction.UserJobTitleChanged, AuditModules.Identity, "User job title changed", "تغيير المسمى الوظيفي لمستخدم"),

        N(AuditAction.AvailabilityChanged, AuditModules.Availability, "Availability changed", "تغيير التوفر"),

        N(AuditAction.LookupItemCreated, AuditModules.Configuration, "List value added", "إضافة قيمة إلى قائمة"),
        N(AuditAction.LookupItemUpdated, AuditModules.Configuration, "List value updated", "تعديل قيمة في قائمة"),
        N(AuditAction.LookupItemActivated, AuditModules.Configuration, "List value activated", "تفعيل قيمة في قائمة"),
        N(AuditAction.LookupItemDeactivated, AuditModules.Configuration, "List value deactivated", "إيقاف قيمة في قائمة"),
        N(AuditAction.LookupItemsReordered, AuditModules.Configuration, "List reordered", "إعادة ترتيب قائمة"),

        S(AuditAction.AuditSettingsChanged, AuditModules.Audit, "Audit settings changed", "تغيير إعدادات التدقيق", critical: true),
        S(AuditAction.AuditSupervisionChanged, AuditModules.Audit, "Audit supervisors changed", "تغيير مشرفي التدقيق"),
        S(AuditAction.AuditExported, AuditModules.Audit, "Audit log exported", "تصدير سجل التدقيق"),
        S(AuditAction.AuditPurged, AuditModules.Audit, "Old audit entries removed", "حذف سجلات التدقيق القديمة"),

        N(AuditAction.NotificationPreferencesChanged, AuditModules.Notifications, "Notification preferences changed", "تغيير تفضيلات الإشعارات"),
        S(AuditAction.UserNotificationPreferencesChanged, AuditModules.Notifications, "User's notification preferences changed", "تغيير تفضيلات إشعارات مستخدم"),
        S(AuditAction.NotificationSettingsChanged, AuditModules.Notifications, "Notification settings changed", "تغيير إعدادات الإشعارات", critical: true),
        N(AuditAction.EmailDeliveryResent, AuditModules.Notifications, "Email resent", "إعادة إرسال بريد"),

        N(AuditAction.WorkItemCreated, AuditModules.WorkItems, "Work item created", "إنشاء موضوع عمل"),
        N(AuditAction.WorkItemUpdated, AuditModules.WorkItems, "Work item updated", "تعديل موضوع عمل"),
        N(AuditAction.WorkItemStatusChanged, AuditModules.WorkItems, "Work item status changed", "تغيير حالة موضوع عمل"),
        N(AuditAction.WorkItemClosureRequested, AuditModules.WorkItems, "Closure approval requested", "طلب اعتماد الإغلاق"),
        N(AuditAction.WorkItemClosureDecided, AuditModules.WorkItems, "Closure request decided", "البت في طلب الإغلاق"),
        S(AuditAction.WorkItemOwnershipTransferred, AuditModules.WorkItems, "Ownership transferred", "نقل الملكية"),
        S(AuditAction.WorkItemPeopleChanged, AuditModules.WorkItems, "Work item people changed", "تغيير أشخاص موضوع العمل"),
        S(AuditAction.WorkItemConfidentialityChanged, AuditModules.WorkItems, "Confidentiality changed", "تغيير مستوى السرية"),
        S(AuditAction.WorkItemRestrictedViewed, AuditModules.WorkItems, "Restricted work item opened", "فتح موضوع عمل مقيد"),
        N(AuditAction.WorkItemSettingsChanged, AuditModules.WorkItems, "Work item settings changed", "تغيير إعدادات موضوعات العمل"),
        N(AuditAction.WorkItemAttachmentAdded, AuditModules.WorkItems, "Attachment added", "إضافة مرفق"),
        N(AuditAction.WorkItemAttachmentRemoved, AuditModules.WorkItems, "Attachment removed", "إزالة مرفق"),
        N(AuditAction.WorkItemAttachmentRestored, AuditModules.WorkItems, "Attachment restored", "استعادة مرفق"),
        S(AuditAction.WorkItemAttachmentDownloaded, AuditModules.WorkItems, "Restricted attachment downloaded", "تنزيل مرفق مقيد"),
        S(AuditAction.AttachmentRejectedInfected, AuditModules.WorkItems, "Infected file refused", "رفض ملف مصاب", critical: true),
        S(AuditAction.AttachmentIntegrityFailed, AuditModules.WorkItems, "Stored file changed on disk", "تغيّر ملف مخزن", critical: true),
        S(AuditAction.WorkItemArchived, AuditModules.WorkItems, "Work item archived", "أرشفة موضوع عمل"),
        S(AuditAction.WorkItemUnarchived, AuditModules.WorkItems, "Work item restored from archive", "استعادة موضوع عمل من الأرشيف"),
        S(AuditAction.WorkItemDeleted, AuditModules.WorkItems, "Work item permanently deleted", "حذف موضوع عمل نهائيًا", critical: true),
        S(AuditAction.WorkItemDeleteRejected, AuditModules.WorkItems, "Work item delete refused", "رفض حذف موضوع عمل"),

        N(AuditAction.TaskCreated, AuditModules.Tasks, "Task created", "إنشاء مهمة"),
        N(AuditAction.TaskUpdated, AuditModules.Tasks, "Task updated", "تعديل مهمة"),
        N(AuditAction.TaskStatusChanged, AuditModules.Tasks, "Task status changed", "تغيير حالة مهمة"),
        S(AuditAction.TaskAssigned, AuditModules.Tasks, "Task assigned", "إسناد مهمة"),
        N(AuditAction.TaskReviewDecided, AuditModules.Tasks, "Task review decided", "البت في مراجعة مهمة"),
        N(AuditAction.TaskDeadlineChanged, AuditModules.Tasks, "Task due date changed", "تغيير موعد استحقاق مهمة"),
        N(AuditAction.TaskReleased, AuditModules.Tasks, "Scheduled task released", "إظهار مهمة مجدولة"),
        N(AuditAction.TaskSeriesChanged, AuditModules.Tasks, "Repeating task changed", "تغيير مهمة متكررة"),
        N(AuditAction.TaskSettingsChanged, AuditModules.Tasks, "Task settings changed", "تغيير إعدادات المهام"),
        N(AuditAction.TaskAttachmentAdded, AuditModules.Tasks, "Task attachment added", "إضافة مرفق إلى مهمة"),
        N(AuditAction.TaskAttachmentRemoved, AuditModules.Tasks, "Task attachment removed", "إزالة مرفق من مهمة"),
        N(AuditAction.TaskAttachmentRestored, AuditModules.Tasks, "Task attachment restored", "استعادة مرفق مهمة"),
        S(AuditAction.TaskArchived, AuditModules.Tasks, "Task archived", "أرشفة مهمة"),
        S(AuditAction.TaskUnarchived, AuditModules.Tasks, "Task restored from archive", "استعادة مهمة من الأرشيف"),
        S(AuditAction.TaskDeleted, AuditModules.Tasks, "Task permanently deleted", "حذف مهمة نهائيًا", critical: true),
        S(AuditAction.TaskDeleteRejected, AuditModules.Tasks, "Task delete refused", "رفض حذف مهمة"),
        N(AuditAction.CalendarEventCreated, AuditModules.Tasks, "Calendar event created", "إنشاء حدث في التقويم"),
        N(AuditAction.CalendarEventChanged, AuditModules.Tasks, "Calendar event changed", "تعديل حدث في التقويم"),
        N(AuditAction.CalendarEventCancelled, AuditModules.Tasks, "Calendar event cancelled", "إلغاء حدث في التقويم"),
        N(AuditAction.LegalDateVerified, AuditModules.Tasks, "Legal date verified", "التحقق من موعد نظامي"),
        N(AuditAction.LegalDateRejected, AuditModules.Tasks, "Legal date returned for correction", "إعادة موعد نظامي للتصحيح"),
        S(AuditAction.RoutingSent, AuditModules.Inbox, "Routing sent", "إرسال معاملة"),
        N(AuditAction.RoutingAcknowledged, AuditModules.Inbox, "Routing acknowledged", "تأكيد استلام معاملة"),
        N(AuditAction.RoutingStarted, AuditModules.Inbox, "Routing started", "بدء العمل على معاملة"),
        N(AuditAction.RoutingCompleted, AuditModules.Inbox, "Routing completed", "إنجاز معاملة"),
        S(AuditAction.RoutingReturned, AuditModules.Inbox, "Routing returned", "إعادة معاملة"),
        S(AuditAction.RoutingCancelled, AuditModules.Inbox, "Routing cancelled", "إلغاء معاملة"),
        S(AuditAction.RoutingForwarded, AuditModules.Inbox, "Routing forwarded", "إحالة معاملة"),
        S(AuditAction.DelegationStarted, AuditModules.Inbox, "Delegation started", "بدء تفويض"),
        S(AuditAction.DelegationEnded, AuditModules.Inbox, "Delegation ended", "انتهاء تفويض"),
        N(AuditAction.InboxSettingsChanged, AuditModules.Inbox, "Inbox settings changed", "تغيير إعدادات صندوق الوارد"),
        N(AuditAction.PerformanceViewed, AuditModules.Performance, "Another person's performance viewed", "الاطلاع على أداء موظف آخر"),
        N(AuditAction.WorkloadRedistributed, AuditModules.Performance, "Work redistributed", "إعادة توزيع العمل"),
        N(AuditAction.TaskEvaluated, AuditModules.Performance, "Task quality evaluated", "تقييم جودة مهمة"),
        N(AuditAction.TaskEvaluationChanged, AuditModules.Performance, "Task evaluation changed", "تعديل تقييم مهمة"),
        N(AuditAction.TaskEvaluationDeleted, AuditModules.Performance, "Task evaluation deleted", "حذف تقييم مهمة"),
        N(AuditAction.TaskSelfAssessed, AuditModules.Performance, "Task self-assessed", "تقييم ذاتي لمهمة"),
        N(AuditAction.KpiSettingsChanged, AuditModules.Performance, "KPI settings changed", "تغيير إعدادات المؤشرات"),
        N(AuditAction.KpiCapacityChanged, AuditModules.Performance, "Personal capacity changed", "تغيير الطاقة الاستيعابية لموظف"),
        N(AuditAction.KpiTargetChanged, AuditModules.Performance, "KPI target changed", "تغيير مستهدف مؤشر"),
        N(AuditAction.KpiExported, AuditModules.Performance, "KPIs exported", "تصدير المؤشرات"),
        N(AuditAction.TaskDelayExcuseRequested, AuditModules.Performance, "Delay excuse requested", "طلب احتساب تأخير معذور"),
        N(AuditAction.TaskDelayExcuseDecided, AuditModules.Performance, "Delay excuse decided", "البت في طلب تأخير معذور"),
        N(AuditAction.TimeEntryCorrected, AuditModules.Performance, "Time entry corrected", "تصحيح وقت مسجل"),
        N(AuditAction.PerformanceSummaryGenerated, AuditModules.Performance, "Performance summary generated", "إصدار ملخص أداء"),
        N(AuditAction.ReportCreated, AuditModules.Reports, "Report created", "إنشاء تقرير"),
        N(AuditAction.ReportUpdated, AuditModules.Reports, "Report details changed", "تعديل بيانات تقرير"),
        S(AuditAction.ReportSubmitted, AuditModules.Reports, "Report submitted for approval", "رفع تقرير للاعتماد"),
        N(AuditAction.ReportDecided, AuditModules.Reports, "Report approval decided", "قرار اعتماد تقرير"),
        N(AuditAction.ReportRecalled, AuditModules.Reports, "Report recalled", "استرجاع تقرير"),
        S(AuditAction.ReportApproverChanged, AuditModules.Reports, "Report approver changed", "تغيير معتمد تقرير"),
        N(AuditAction.ReportFinalised, AuditModules.Reports, "Report finalised", "اعتماد تقرير بلا خطوات"),
        N(AuditAction.ReportIssued, AuditModules.Reports, "Report issued", "إصدار تقرير"),
        S(AuditAction.ReportDistributed, AuditModules.Reports, "Report sent for information", "إرسال تقرير للاطلاع"),
        N(AuditAction.ReportRevised, AuditModules.Reports, "Report revision started", "بدء مراجعة تقرير"),
        N(AuditAction.ReportRevisionDiscarded, AuditModules.Reports, "Report revision discarded", "تجاهل مراجعة تقرير"),
        N(AuditAction.ReportCancelled, AuditModules.Reports, "Report cancelled", "إلغاء تقرير"),
        S(AuditAction.ReportPeopleChanged, AuditModules.Reports, "Report people changed", "تغيير أشخاص تقرير"),
        S(AuditAction.ReportAuthorChanged, AuditModules.Reports, "Report author changed", "تغيير كاتب تقرير"),
        S(AuditAction.ReportConfidentialityChanged, AuditModules.Reports, "Report confidentiality raised", "رفع سرية تقرير"),
        N(AuditAction.ReportExported, AuditModules.Reports, "Report printed", "طباعة تقرير"),
        N(AuditAction.ReportFollowUpCreated, AuditModules.Reports, "Follow-up task created from a report", "إنشاء مهمة متابعة من تقرير"),
        N(AuditAction.ReportAttachmentAdded, AuditModules.Reports, "Report attachment added", "إضافة مرفق لتقرير"),
        N(AuditAction.ReportAttachmentRemoved, AuditModules.Reports, "Report attachment removed", "إزالة مرفق من تقرير"),
        N(AuditAction.ReportAttachmentRestored, AuditModules.Reports, "Report attachment restored", "استعادة مرفق تقرير"),
        N(AuditAction.ReportArchived, AuditModules.Reports, "Report archived", "أرشفة تقرير"),
        N(AuditAction.ReportUnarchived, AuditModules.Reports, "Report restored from archive", "استعادة تقرير من الأرشيف"),
        S(AuditAction.ReportDeleted, AuditModules.Reports, "Report deleted", "حذف تقرير", critical: true),
        S(AuditAction.ReportDeleteRejected, AuditModules.Reports, "Report delete refused", "رفض حذف تقرير"),
        N(AuditAction.ReportTemplateCreated, AuditModules.Reports, "Report template created", "إنشاء قالب تقرير"),
        N(AuditAction.ReportTemplateChanged, AuditModules.Reports, "Report template changed", "تعديل قالب تقرير"),
        N(AuditAction.ReportTemplateActivation, AuditModules.Reports, "Report template activated or deactivated", "تفعيل أو إيقاف قالب تقرير"),
        N(AuditAction.ReportSettingsChanged, AuditModules.Reports, "Report settings changed", "تغيير إعدادات التقارير"),

        S(AuditAction.CorrespondenceRegistered, AuditModules.Correspondence, "Letter registered", "تسجيل مراسلة"),
        S(AuditAction.CorrespondenceUpdated, AuditModules.Correspondence, "Letter details changed", "تعديل بيانات مراسلة"),
        S(AuditAction.CorrespondenceStarted, AuditModules.Correspondence, "Letter started", "بدء معالجة مراسلة"),
        S(AuditAction.CorrespondenceDeadlineChanged, AuditModules.Correspondence, "Letter reply deadline changed", "تغيير موعد الرد على مراسلة"),
        S(AuditAction.CorrespondenceSubmitted, AuditModules.Correspondence, "Letter submitted for approval", "رفع مراسلة للاعتماد"),
        S(AuditAction.CorrespondenceDecided, AuditModules.Correspondence, "Letter approval decided", "قرار اعتماد مراسلة"),
        S(AuditAction.CorrespondenceRecalled, AuditModules.Correspondence, "Letter taken back to draft", "استرجاع مراسلة إلى مسودة"),
        S(AuditAction.CorrespondenceSent, AuditModules.Correspondence, "Letter marked as sent", "تحديد مراسلة كمرسلة"),
        S(AuditAction.CorrespondenceAnswered, AuditModules.Correspondence, "Letter answered", "الرد على مراسلة"),
        S(AuditAction.CorrespondenceClosed, AuditModules.Correspondence, "Letter closed", "إغلاق مراسلة"),
        S(AuditAction.CorrespondenceReopened, AuditModules.Correspondence, "Letter reopened", "إعادة فتح مراسلة"),
        S(AuditAction.CorrespondenceCancelled, AuditModules.Correspondence, "Letter cancelled", "إلغاء مراسلة"),
        S(AuditAction.CorrespondenceResponsibleChanged, AuditModules.Correspondence, "Letter responsible person changed", "تغيير المسؤول عن مراسلة"),
        S(AuditAction.CorrespondenceLinked, AuditModules.Correspondence, "Letter linked to a work item", "ربط مراسلة بموضوع عمل"),
        S(AuditAction.CorrespondenceFollowUpCreated, AuditModules.Correspondence, "Follow-up task created from a letter", "إنشاء مهمة متابعة من مراسلة"),
        S(AuditAction.CorrespondenceAttachmentAdded, AuditModules.Correspondence, "Letter attachment added", "إضافة مرفق لمراسلة"),
        S(AuditAction.CorrespondenceAttachmentRemoved, AuditModules.Correspondence, "Letter attachment removed", "إزالة مرفق من مراسلة"),
        S(AuditAction.CorrespondenceAttachmentRestored, AuditModules.Correspondence, "Letter attachment restored", "استعادة مرفق مراسلة"),
        S(AuditAction.CorrespondenceArchived, AuditModules.Correspondence, "Letter archived", "أرشفة مراسلة"),
        S(AuditAction.CorrespondenceUnarchived, AuditModules.Correspondence, "Letter restored from archive", "استعادة مراسلة من الأرشيف"),
        S(AuditAction.CorrespondenceViewed, AuditModules.Correspondence, "Letter opened", "فتح مراسلة"),
        S(AuditAction.CorrespondenceAttachmentRenamed, AuditModules.Correspondence, "Letter attachment renamed", "إعادة تسمية مرفق مراسلة"),
        S(AuditAction.TaskConfidentialViewed, AuditModules.Tasks, "Restricted task opened", "فتح مهمة مقيدة"),
        S(AuditAction.ReportConfidentialViewed, AuditModules.Reports, "Restricted report opened", "فتح تقرير مقيد"),
        S(AuditAction.RecordHandedOver, AuditModules.WorkItems, "Record handed over without opening it", "تسليم سجل دون الاطلاع عليه", critical: true),
        S(AuditAction.FullAccessGiven, AuditModules.Identity, "Access to every restricted record given", "منح الاطلاع على كل السجلات المقيدة", critical: true),

        // Feature 11: documents. Openings are written for restricted documents only, every time (DR17)
        N(AuditAction.DocumentAdded, AuditModules.Documents, "Document added", "إضافة مستند"),
        N(AuditAction.DocumentDetailsChanged, AuditModules.Documents, "Document details changed", "تعديل بيانات مستند"),
        N(AuditAction.DocumentVersionAdded, AuditModules.Documents, "Document version added", "إضافة إصدار من مستند"),
        N(AuditAction.DocumentVersionWithdrawn, AuditModules.Documents, "Document version withdrawn", "سحب إصدار من مستند"),
        N(AuditAction.DocumentVersionApproved, AuditModules.Documents, "Document version approved", "اعتماد إصدار من مستند"),
        N(AuditAction.DocumentApprovalRemoved, AuditModules.Documents, "Document approval removed", "إزالة اعتماد إصدار من مستند"),
        S(AuditAction.DocumentLinked, AuditModules.Documents, "Document linked to a record", "ربط مستند بسجل"),
        S(AuditAction.DocumentHoldPlaced, AuditModules.Documents, "Legal hold placed", "وضع الحجز النظامي على مستند"),
        S(AuditAction.DocumentHoldReleased, AuditModules.Documents, "Legal hold released", "رفع الحجز النظامي عن مستند"),
        S(AuditAction.DocumentPeopleChanged, AuditModules.Documents, "Document people changed", "تغيير الأشخاص على مستند"),
        N(AuditAction.DocumentLevelRaised, AuditModules.Documents, "Document made restricted", "تقييد مستند"),
        S(AuditAction.DocumentLevelLowered, AuditModules.Documents, "Document made internal", "إلغاء تقييد مستند"),
        N(AuditAction.DocumentSent, AuditModules.Documents, "Document sent", "إرسال مستند"),
        N(AuditAction.DocumentArchived, AuditModules.Documents, "Document archived", "أرشفة مستند"),
        N(AuditAction.DocumentUnarchived, AuditModules.Documents, "Document restored from archive", "استعادة مستند من الأرشيف"),
        S(AuditAction.DocumentHandedOver, AuditModules.Documents, "Document handed over without opening it", "تسليم مستند دون الاطلاع عليه", critical: true),
        S(AuditAction.DocumentDeleted, AuditModules.Documents, "Document permanently deleted", "حذف مستند نهائيًا", critical: true),
        S(AuditAction.DocumentDeleteRejected, AuditModules.Documents, "Document delete refused", "رفض حذف مستند"),
        S(AuditAction.DocumentViewed, AuditModules.Documents, "Restricted document opened", "فتح مستند مقيد"),
        S(AuditAction.DocumentFileOpened, AuditModules.Documents, "File of a restricted document opened", "فتح ملف من مستند مقيد"),
    ];

    private static readonly Dictionary<AuditAction, AuditEventDefinition> ByAction = All.ToDictionary(e => e.Action);

    public static AuditEventDefinition Get(AuditAction action) => ByAction[action];

    public static bool TryParse(string? value, out AuditEventDefinition definition)
    {
        definition = null!;
        return Enum.TryParse<AuditAction>(value, ignoreCase: false, out var action)
            && Enum.IsDefined(action) && ByAction.TryGetValue(action, out definition!);
    }

    /// <summary>Modules that hold at least one security event keep them at least 730 days.</summary>
    public static int MinimumRetentionFor(string module) =>
        All.Any(e => e.Module == module && e.IsSecurity) ? MinimumSecurityRetentionDays : MinimumRetentionDays;
}
