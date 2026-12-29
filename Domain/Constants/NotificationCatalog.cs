namespace Domain.Constants;

/// <summary>Stable keys of every notification type (feature 04, 03-design §4 and 09 §6).</summary>
public static class NotificationTypes
{
    public const string PasswordChanged = "account.password_changed";
    public const string PasswordResetByAdmin = "account.password_reset_by_admin";
    public const string NewSignIn = "account.new_sign_in";
    public const string SuspiciousSession = "account.suspicious_session";
    public const string AccountLocked = "account.locked";
    public const string RolesChanged = "access.roles_changed";
    public const string PermissionExceptionChanged = "access.permission_exception_changed";
    public const string JobTitleChanged = "access.job_title_changed";
    public const string AvailabilityChangedByOther = "availability.changed_by_other";
    public const string AvailableAgain = "availability.available_again";
    public const string AuditAlert = "audit.alert";
    public const string SupervisionAssigned = "audit.supervision_assigned";
    public const string ActionReminder = "action.reminder";
    public const string ActionEscalation = "action.escalation";

    // Feature 05: work items (03-design §8, 09 §10, 11 §8)
    public const string WorkItemOwnerAssigned = "work_item.owner_assigned";
    public const string WorkItemOwnershipRemoved = "work_item.ownership_removed";
    public const string WorkItemPeopleAdded = "work_item.people_added";
    public const string WorkItemStatusChanged = "work_item.status_changed";
    public const string WorkItemClosureRequested = "work_item.closure_requested";
    public const string WorkItemClosureDecided = "work_item.closure_decided";
    public const string WorkItemUpdateRequested = "work_item.update_requested";
    public const string WorkItemMentioned = "work_item.mentioned";
    public const string WorkItemConfidentialityChanged = "work_item.confidentiality_changed";
    public const string WorkItemAttachmentAdded = "work_item.attachment_added";
    public const string WorkItemArchived = "work_item.archived";
    public const string WorkItemUnarchived = "work_item.unarchived";
    public const string WorkItemDeleted = "work_item.deleted";

    // Feature 06: tasks and calendar (03-design §13, 09 §8, 10 TA11)
    public const string TaskAssigned = "task.assigned";
    public const string TaskUnassigned = "task.unassigned";
    public const string TaskReviewRequested = "task.review_requested";
    public const string TaskReviewDecided = "task.review_decided";
    public const string TaskStatusChanged = "task.status_changed";
    public const string TaskDeadlineChanged = "task.deadline_changed";
    public const string TaskDueSoon = "task.due_soon";
    public const string TaskOverdue = "task.overdue";
    public const string TaskMentioned = "task.mentioned";
    public const string TaskParticipantAdded = "task.participant_added";
    public const string TaskAttachmentAdded = "task.attachment_added";
    public const string TaskReleased = "task.released";
    public const string TaskReleaseFailed = "task.release_failed";
    public const string TaskSeriesStopped = "task.series_stopped";
    public const string CalendarEventInvited = "calendar.event_invited";
    public const string LegalDateVerifyRequested = "calendar.legal_date_verify_requested";
    public const string LegalDateDecided = "calendar.legal_date_decided";

    // Feature 07: inbox and routing (03-design §11)
    public const string InboxReceived = "inbox.received";
    public const string InboxCompleted = "inbox.completed";
    public const string InboxReturned = "inbox.returned";
    public const string InboxCancelled = "inbox.cancelled";
    public const string InboxForwarded = "inbox.forwarded";
    public const string InboxOverdue = "inbox.overdue";

    // Feature 08: workload and KPIs (03-design §12, X4, X5, X11)
    public const string TaskEvaluated = "task.evaluated";
    public const string TaskExcuseRequested = "task.excuse_requested";
    public const string TaskExcuseDecided = "task.excuse_decided";
    public const string KpiWeeklyDigest = "kpi.weekly_digest";
    public const string KpiOverloaded = "kpi.overloaded";
    public const string KpiOverdueThreshold = "kpi.overdue_threshold";

    // Feature 09: reports (03-design §12, 09 §6)
    public const string ReportApprovalRequested = "report.approval_requested";
    public const string ReportApproved = "report.approved";
    public const string ReportReturned = "report.returned";
    public const string ReportRecalled = "report.recalled";
    public const string ReportIssued = "report.issued";
    public const string ReportContributorAdded = "report.contributor_added";
    public const string ReportAuthorChanged = "report.author_changed";
    public const string ReportDueSoon = "report.due_soon";
    public const string ReportOverdue = "report.overdue";
    public const string ReportCancelled = "report.cancelled";
    public const string ReportMentioned = "report.mentioned";

    // Feature 10: correspondence (03-design §12)
    public const string CorrespondenceAssigned = "correspondence.assigned";
    public const string CorrespondenceUnassigned = "correspondence.unassigned";
    public const string CorrespondenceApprovalRequested = "correspondence.approval_requested";
    public const string CorrespondenceApproved = "correspondence.approved";
    public const string CorrespondenceReturned = "correspondence.returned";
    public const string CorrespondenceRecalled = "correspondence.recalled";

    /// <summary>Also sent to people who can no longer open the record: with its reference, without a link.</summary>
    public static IReadOnlySet<string> AccessEnded { get; } = new HashSet<string> { InboxCancelled, CorrespondenceUnassigned, CorrespondenceRecalled };

    public const string CorrespondenceAnswered = "correspondence.answered";
    public const string CorrespondenceDueSoon = "correspondence.due_soon";
    public const string CorrespondenceOverdue = "correspondence.overdue";
    public const string CorrespondenceCancelled = "correspondence.cancelled";

    // Feature 11: documents (03-design §12)
    public const string DocumentVersionAdded = "document.version_added";
    public const string DocumentApproved = "document.approved";
    public const string DocumentHoldPlaced = "document.hold_placed";
    public const string DocumentHoldReleased = "document.hold_released";
    public const string DocumentPersonAdded = "document.person_added";
}

public static class NotificationCategories
{
    public const string AccountSecurity = "account_security";
    public const string Access = "access";
    public const string Availability = "availability";
    public const string Audit = "audit";
    public const string ActionRequired = "action_required";
    public const string WorkItems = "work_items";
    public const string Tasks = "tasks";
    public const string Inbox = "inbox";
    public const string Performance = "performance";
    public const string Reports = "reports";
    public const string Correspondence = "correspondence";
    public const string Documents = "documents";

    public sealed record Definition(string Key, string NameEn, string NameAr, int Order);

    public static IReadOnlyList<Definition> All { get; } =
    [
        new(ActionRequired, "Action required", "بانتظار إجرائك", 10),
        new(AccountSecurity, "Account & security", "الحساب والأمان", 20),
        new(Access, "Access", "الصلاحيات", 30),
        new(Availability, "Availability", "التوفر", 40),
        new(Audit, "Audit", "التدقيق", 50),
        new(WorkItems, "Work items", "موضوعات العمل", 15),
        new(Tasks, "Tasks", "المهام", 16),
        new(Inbox, "Inbox", "صندوق الوارد", 17),
        new(Performance, "Workload & performance", "عبء العمل والأداء", 18),
        new(Reports, "Reports", "التقارير", 19),
        new(Correspondence, "Correspondence", "المراسلات", 19),
        new(Documents, "Documents", "المستندات", 19),
    ];

    public static Definition Get(string key) => All.First(c => c.Key == key);
}

/// <summary>Who may receive a type; used to list only relevant types in a user's preferences (05-api §2).</summary>
public enum NotificationAudience
{
    /// <summary>The user the event is about (their own account, access, availability, work).</summary>
    Personal,
    /// <summary>Audit alert recipients: they must still be allowed to see the audit entry (N5).</summary>
    AuditReaders,
}

/// <summary>One notification type (N1): defined in code, configured (defaults / locks / choices) in the database.</summary>
public sealed record NotificationTypeDefinition(
    string Key,
    string Category,
    string NameEn,
    string NameAr,
    string DescriptionEn,
    string DescriptionAr,
    NotificationChannel Channels,
    NotificationChannel DefaultOn,
    NotificationChannel Mandatory,
    NotificationAudience Audience,
    bool NotifyActor,
    bool IsHighPriority,
    TimeSpan? Throttle)
{
    public bool Supports(NotificationChannel channel) => (Channels & channel) == channel;
    public bool IsMandatory(NotificationChannel channel) => (Mandatory & channel) == channel;
    public bool IsDefaultOn(NotificationChannel channel) => (DefaultOn & channel) == channel;
}

/// <summary>Every notification type (03-design §4, 09 §6). Later features add their types here.</summary>
public static class NotificationCatalog
{
    private const NotificationChannel Both = NotificationChannel.InApp | NotificationChannel.Email;
    private const NotificationChannel InApp = NotificationChannel.InApp;
    private const NotificationChannel Email = NotificationChannel.Email;
    private const NotificationChannel None = NotificationChannel.None;

    public static IReadOnlyList<NotificationTypeDefinition> All { get; } =
    [
        new(NotificationTypes.ActionReminder, NotificationCategories.ActionRequired,
            "Items waiting for your action", "عناصر بانتظار إجرائك",
            "High-priority items you have not acted on yet. Always sent until you act.",
            "العناصر عالية الأولوية التي لم تتخذ فيها إجراءً بعد. تُرسل دائمًا حتى تتخذ الإجراء.",
            Both, Both, Both, NotificationAudience.Personal, NotifyActor: true, IsHighPriority: true, Throttle: null),
        new(NotificationTypes.ActionEscalation, NotificationCategories.ActionRequired,
            "Escalated items of others", "عناصر مصعّدة لزملاء",
            "Items someone has not acted on in time, escalated to you.",
            "عناصر لم يتخذ فيها زميل إجراءً في الوقت المحدد، صُعّدت إليك.",
            Both, Both, Email, NotificationAudience.Personal, NotifyActor: false, IsHighPriority: true, Throttle: null),

        new(NotificationTypes.PasswordChanged, NotificationCategories.AccountSecurity,
            "Your password was changed", "تغيير كلمة المرور",
            "When the password of your account changes.", "عند تغيير كلمة مرور حسابك.",
            Both, Both, Email, NotificationAudience.Personal, NotifyActor: true, IsHighPriority: true, Throttle: null),
        new(NotificationTypes.PasswordResetByAdmin, NotificationCategories.AccountSecurity,
            "Password reset by an administrator", "إعادة تعيين كلمة المرور من المدير",
            "When an administrator gives you a temporary password.", "عند منحك كلمة مرور مؤقتة من المدير.",
            Both, Both, Email, NotificationAudience.Personal, NotifyActor: false, IsHighPriority: true, Throttle: null),
        new(NotificationTypes.NewSignIn, NotificationCategories.AccountSecurity,
            "New sign-in to your account", "تسجيل دخول جديد إلى حسابك",
            "When your account is used from a browser or device not seen before.",
            "عند استخدام حسابك من متصفح أو جهاز لم يُستخدم من قبل.",
            Both, InApp, None, NotificationAudience.Personal, NotifyActor: true, IsHighPriority: false, Throttle: TimeSpan.FromHours(24)),
        new(NotificationTypes.SuspiciousSession, NotificationCategories.AccountSecurity,
            "Sessions ended for your safety", "إنهاء الجلسات لحمايتك",
            "When an old sign-in token is reused and all your sessions are ended.",
            "عند إعادة استخدام رمز دخول قديم وإنهاء جميع جلساتك.",
            Both, Both, Email, NotificationAudience.Personal, NotifyActor: true, IsHighPriority: true, Throttle: TimeSpan.FromMinutes(10)),
        new(NotificationTypes.AccountLocked, NotificationCategories.AccountSecurity,
            "Account locked", "قفل الحساب",
            "When your account is locked after failed sign-ins (email only: you cannot sign in).",
            "عند قفل حسابك بعد محاولات دخول فاشلة (بالبريد فقط لأنك لا تستطيع الدخول).",
            Email, Email, Email, NotificationAudience.Personal, NotifyActor: true, IsHighPriority: true, Throttle: TimeSpan.FromMinutes(15)),

        new(NotificationTypes.RolesChanged, NotificationCategories.Access,
            "Your roles changed", "تغيير أدوارك",
            "When roles are given to you or taken from you.", "عند منحك أدوارًا أو سحبها منك.",
            Both, InApp, None, NotificationAudience.Personal, NotifyActor: false, IsHighPriority: false, Throttle: TimeSpan.FromMinutes(10)),
        new(NotificationTypes.PermissionExceptionChanged, NotificationCategories.Access,
            "Your permission exceptions changed", "تغيير استثناءات صلاحياتك",
            "When a permission is granted or denied to you personally.", "عند منحك صلاحية أو حجبها عنك بشكل خاص.",
            Both, InApp, None, NotificationAudience.Personal, NotifyActor: false, IsHighPriority: false, Throttle: TimeSpan.FromMinutes(10)),
        new(NotificationTypes.JobTitleChanged, NotificationCategories.Access,
            "Your job title changed", "تغيير مسماك الوظيفي",
            "When your job title (and so its roles) changes.", "عند تغيير مسماك الوظيفي (وبالتالي أدواره).",
            Both, Both, None, NotificationAudience.Personal, NotifyActor: false, IsHighPriority: false, Throttle: null),

        new(NotificationTypes.AvailabilityChangedByOther, NotificationCategories.Availability,
            "Your availability was changed", "تغيير حالة توفرك",
            "When someone else marks you available or not available.", "عند تحديد غيرك لحالة توفرك.",
            Both, InApp, None, NotificationAudience.Personal, NotifyActor: false, IsHighPriority: false, Throttle: null),
        new(NotificationTypes.AvailableAgain, NotificationCategories.Availability,
            "You are available again", "أصبحت متاحًا مجددًا",
            "On the date you set to be available again.", "في التاريخ الذي حددته لعودتك متاحًا.",
            InApp, InApp, None, NotificationAudience.Personal, NotifyActor: true, IsHighPriority: false, Throttle: null),

        new(NotificationTypes.AuditAlert, NotificationCategories.Audit,
            "Audit alerts", "تنبيهات التدقيق",
            "Events you are set to be alerted about in the audit settings.", "الأحداث المحدد تنبيهك بها في إعدادات التدقيق.",
            Both, Both, None, NotificationAudience.AuditReaders, NotifyActor: true, IsHighPriority: false, Throttle: TimeSpan.FromMinutes(10)),
        new(NotificationTypes.SupervisionAssigned, NotificationCategories.Audit,
            "You supervise new employees", "أصبحت مشرفًا على موظفين",
            "When you are made audit supervisor of employees.", "عند تعيينك مشرف تدقيق على موظفين.",
            Both, InApp, None, NotificationAudience.Personal, NotifyActor: false, IsHighPriority: false, Throttle: TimeSpan.FromMinutes(10)),

        W(NotificationTypes.WorkItemOwnerAssigned, "You own a work item", "أصبحت مالك موضوع عمل",
            "When a work item is registered for you or transferred to you.", "عند تسجيل موضوع عمل باسمك أو نقله إليك.", Both, null),
        W(NotificationTypes.WorkItemOwnershipRemoved, "Work item transferred away", "نقل موضوع عمل منك",
            "When a work item you own is transferred to someone else.", "عند نقل موضوع عمل تملكه إلى شخص آخر.", InApp, null),
        W(NotificationTypes.WorkItemPeopleAdded, "Added to a work item", "إضافتك إلى موضوع عمل",
            "When you are added to a work item as a member or viewer.", "عند إضافتك إلى موضوع عمل عضوًا أو مطّلعًا.", InApp, null),
        W(NotificationTypes.WorkItemStatusChanged, "Work item status changed", "تغيير حالة موضوع عمل",
            "When someone else holds, resumes, closes, reopens or cancels a work item you are on.",
            "عند تعليق أو استئناف أو إغلاق أو إعادة فتح أو إلغاء موضوع عمل أنت فيه من قبل غيرك.", InApp, TimeSpan.FromMinutes(10)),
        W(NotificationTypes.WorkItemClosureRequested, "Closure approval requested", "طلب اعتماد إغلاق",
            "When you are asked to approve closing a work item.", "عند طلب اعتمادك لإغلاق موضوع عمل.", Both, null, high: true),
        W(NotificationTypes.WorkItemClosureDecided, "Closure request decided", "البت في طلب الإغلاق",
            "When closing a work item is approved or rejected.", "عند اعتماد إغلاق موضوع عمل أو رفضه.", Both, null),
        W(NotificationTypes.WorkItemUpdateRequested, "Progress update requested", "طلب تحديث عن الإنجاز",
            "When someone asks you for a progress update on a work item you own.", "عند طلب تحديث عن إنجاز موضوع عمل تملكه.", Both, null),
        W(NotificationTypes.WorkItemMentioned, "Mentioned in a comment", "الإشارة إليك في تعليق",
            "When someone mentions you in a work item comment.", "عند الإشارة إليك في تعليق على موضوع عمل.", InApp, null),
        W(NotificationTypes.WorkItemConfidentialityChanged, "Confidentiality changed", "تغيير مستوى السرية",
            "When someone else changes the confidentiality of a work item you are on.", "عند تغيير غيرك لمستوى سرية موضوع عمل أنت فيه.", InApp, null),
        W(NotificationTypes.WorkItemAttachmentAdded, "Files added to a work item", "إضافة ملفات إلى موضوع عمل",
            "When someone else adds files to a work item you are on.", "عند إضافة غيرك ملفات إلى موضوع عمل أنت فيه.", InApp, TimeSpan.FromMinutes(10)),
        W(NotificationTypes.WorkItemArchived, "Work item archived", "أرشفة موضوع عمل",
            "When a work item you are on is archived.", "عند أرشفة موضوع عمل أنت فيه.", InApp, null),
        W(NotificationTypes.WorkItemUnarchived, "Work item restored", "استعادة موضوع عمل",
            "When a work item you are on is restored from the archive.", "عند استعادة موضوع عمل أنت فيه من الأرشيف.", InApp, null),
        W(NotificationTypes.WorkItemDeleted, "Work item deleted", "حذف موضوع عمل",
            "When a work item you were on is permanently deleted.", "عند الحذف النهائي لموضوع عمل كنت فيه.", Both, null),

        T(NotificationTypes.TaskAssigned, "A task is assigned to you", "إسناد مهمة إليك",
            "When a task is given to you.", "عند إسناد مهمة إليك.", Both, null),
        T(NotificationTypes.TaskUnassigned, "A task was taken from you", "سحب مهمة منك",
            "When a task you had is given to someone else.", "عند إسناد مهمة كانت لديك إلى شخص آخر.", InApp, null),
        T(NotificationTypes.TaskReviewRequested, "Task waiting for your review", "مهمة بانتظار مراجعتك",
            "When a task you review is submitted.", "عند تقديم مهمة تراجعها.", Both, null, high: true),
        T(NotificationTypes.TaskReviewDecided, "Task review decided", "البت في مراجعة مهمة",
            "When a task is approved or returned for changes.", "عند اعتماد مهمة أو إعادتها للتعديل.", Both, null),
        T(NotificationTypes.TaskStatusChanged, "Task status changed", "تغيير حالة مهمة",
            "When someone else completes, holds, resumes, cancels or reopens a task of yours.",
            "عند إنجاز غيرك لمهمة تخصك أو تعليقها أو استئنافها أو إلغائها أو إعادة فتحها.", InApp, TimeSpan.FromMinutes(10)),
        T(NotificationTypes.TaskDeadlineChanged, "Task due date changed", "تغيير موعد استحقاق مهمة",
            "When the due date of your task is set, moved or removed.", "عند تحديد موعد استحقاق مهمتك أو تغييره أو إزالته.", Both, null),
        T(NotificationTypes.TaskDueSoon, "Task due soon", "مهمة يقترب موعدها",
            "A few working days before your task is due.", "قبل موعد استحقاق مهمتك بأيام عمل قليلة.", Both, null),
        T(NotificationTypes.TaskOverdue, "Task overdue", "مهمة متأخرة",
            "When your task passes its due date.", "عند تجاوز مهمتك موعد استحقاقها.", Both, null),
        T(NotificationTypes.TaskMentioned, "Mentioned on a task", "الإشارة إليك في مهمة",
            "When someone mentions you in a task comment.", "عند الإشارة إليك في تعليق على مهمة.", InApp, null),
        T(NotificationTypes.TaskParticipantAdded, "Added to a task", "إضافتك إلى مهمة",
            "When you are added to a task as a participant.", "عند إضافتك مشاركًا في مهمة.", InApp, null),
        T(NotificationTypes.TaskAttachmentAdded, "Files added to a task", "إضافة ملفات إلى مهمة",
            "When someone else adds files to a task of yours.", "عند إضافة غيرك ملفات إلى مهمة تخصك.", InApp, TimeSpan.FromMinutes(10)),
        T(NotificationTypes.TaskReleased, "Scheduled task now visible", "ظهور مهمة مجدولة",
            "When a task you scheduled appears to its assignee.", "عند ظهور مهمة جدولتها لمن أُسندت إليه.", InApp, null),
        T(NotificationTypes.TaskReleaseFailed, "Scheduled task needs attention", "مهمة مجدولة تحتاج إلى متابعة",
            "When a task you scheduled could not be shown to its assignee as planned.",
            "عند تعذّر إظهار مهمة جدولتها لمن أُسندت إليه كما خُطط.", Both, null),
        T(NotificationTypes.TaskSeriesStopped, "Repeating task stopped", "إيقاف مهمة متكررة",
            "When a repeating task you created stops by itself.", "عند توقف مهمة متكررة أنشأتها تلقائيًا.", InApp, null),
        T(NotificationTypes.CalendarEventInvited, "Calendar invitations", "دعوات التقويم",
            "When you are invited to an event, or its date, time or status changes.",
            "عند دعوتك إلى حدث أو تغيير تاريخه أو وقته أو حالته.", Both, null),
        T(NotificationTypes.LegalDateVerifyRequested, "Legal date to verify", "موعد نظامي للتحقق",
            "When you are asked to verify a legal date.", "عند طلب تحققك من موعد نظامي.", Both, null, high: true),
        T(NotificationTypes.LegalDateDecided, "Legal date checked", "نتيجة التحقق من موعد نظامي",
            "When a legal date you added is verified or returned.", "عند التحقق من موعد نظامي أضفته أو إعادته.", InApp, null),

        I(NotificationTypes.InboxReceived, "Something was sent to you", "وصول معاملة إليك",
            "When someone sends, forwards or delegates a work item or task to you.",
            "عند إرسال موضوع عمل أو مهمة إليك أو إحالتها أو تفويضك بها.", Both),
        I(NotificationTypes.InboxCompleted, "Your request was completed", "إنجاز طلبك",
            "When someone completes something you sent them.", "عند إنجاز من أرسلت إليه طلبك.", Both),
        I(NotificationTypes.InboxReturned, "Your request was returned", "إعادة طلبك",
            "When someone returns something you sent them.", "عند إعادة من أرسلت إليه طلبك.", Both),
        I(NotificationTypes.InboxCancelled, "A request to you was cancelled", "إلغاء طلب وارد إليك",
            "When a request sent to you is cancelled by its sender or because the record ended.",
            "عند إلغاء طلب وارد إليك من مرسله أو بسبب انتهاء السجل.", InApp),
        I(NotificationTypes.InboxForwarded, "Your request was forwarded", "إحالة طلبك",
            "When someone forwards something you sent them to another person.", "عند إحالة من أرسلت إليه طلبك إلى شخص آخر.", InApp),
        I(NotificationTypes.InboxOverdue, "Request overdue", "طلب متأخر",
            "When something sent to you passes its deadline.", "عند تجاوز طلب وارد إليك موعده.", Both),

        T(NotificationTypes.TaskEvaluated, "Your task was evaluated", "تقييم مهمتك",
            "When someone rates the quality of a task you did.", "عند تقييم جودة مهمة أنجزتها.", NotificationChannel.InApp, null),
        T(NotificationTypes.TaskExcuseRequested, "Delay excuse to decide", "طلب احتساب تأخير بانتظارك",
            "When someone asks you to excuse the delay of a task.", "عند طلب احتساب تأخير مهمة معذورًا.", Both, null, high: true),
        T(NotificationTypes.TaskExcuseDecided, "Delay excuse decided", "البت في طلب التأخير المعذور",
            "When your request to excuse a delay is approved or rejected.", "عند قبول طلبك احتساب التأخير معذورًا أو رفضه.",
            NotificationChannel.InApp, null),
        P(NotificationTypes.KpiWeeklyDigest, "Weekly workload digest", "ملخص العبء الأسبوعي",
            "Every week: overloaded people, overdue work, KPIs that dropped, waiting reviews.",
            "أسبوعيًا: الموظفون ذوو العبء المرتفع، والأعمال المتأخرة، والمؤشرات المنخفضة، والمراجعات المنتظرة.",
            NotificationChannel.Email, NotificationChannel.Email),
        P(NotificationTypes.KpiOverloaded, "Someone is overloaded", "عبء مرتفع لموظف",
            "When a person's load goes above their capacity.", "عند تجاوز عبء موظف طاقته الاستيعابية.",
            NotificationChannel.InApp, NotificationChannel.InApp),
        P(NotificationTypes.KpiOverdueThreshold, "Many overdue tasks", "مهام متأخرة كثيرة",
            "When a person's overdue tasks reach the alert count.", "عند بلوغ المهام المتأخرة لموظف حد التنبيه.", Both, Both),

        R(NotificationTypes.ReportApprovalRequested, "Report waiting for your approval", "تقرير بانتظار اعتمادك",
            "When a report reaches the approval step you were chosen for.", "عند وصول تقرير إلى خطوة الاعتماد المختار لها.", Both, high: true),
        R(NotificationTypes.ReportApproved, "Report approved", "اعتماد تقرير",
            "When a report you write passes its last approval step.", "عند اعتماد تقرير تكتبه في آخر خطوة.", Both),
        R(NotificationTypes.ReportReturned, "Report returned for changes", "إعادة تقرير للتعديل",
            "When an approver returns a report you write, with a note.", "عند إعادة معتمد تقريرًا تكتبه مع ملاحظة.", Both, high: true),
        R(NotificationTypes.ReportRecalled, "Report taken back", "استرجاع تقرير",
            "When a report waiting for your approval is taken back by its author.", "عند استرجاع الكاتب تقريرًا كان بانتظار اعتمادك.", InApp),
        R(NotificationTypes.ReportIssued, "Report issued", "إصدار تقرير",
            "When a report you wrote or approved is issued.", "عند إصدار تقرير كتبته أو اعتمدته.", InApp),
        R(NotificationTypes.ReportContributorAdded, "Added to a report", "إضافتك إلى تقرير",
            "When you are added to a report as a contributor.", "عند إضافتك مشاركًا في كتابة تقرير.", InApp),
        R(NotificationTypes.ReportAuthorChanged, "Report author changed", "تغيير كاتب تقرير",
            "When a report is given to you, or taken from you.", "عند إسناد تقرير إليك أو سحبه منك.", Both),
        R(NotificationTypes.ReportDueSoon, "Report due soon", "تقرير يقترب موعده",
            "A few days before a report you write is due.", "قبل موعد تقرير تكتبه بأيام قليلة.", InApp),
        R(NotificationTypes.ReportOverdue, "Report overdue", "تقرير متأخر",
            "When a report you write passes its due date.", "عند تجاوز تقرير تكتبه موعده.", Both, high: true),
        R(NotificationTypes.ReportCancelled, "Report cancelled", "إلغاء تقرير",
            "When a report you are on is cancelled.", "عند إلغاء تقرير أنت فيه.", InApp),
        R(NotificationTypes.ReportMentioned, "Mentioned on a report", "الإشارة إليك في تقرير",
            "When someone mentions you in a report comment.", "عند الإشارة إليك في تعليق على تقرير.", InApp),

        C(NotificationTypes.CorrespondenceAssigned, "A letter is given to you", "إسناد مراسلة إليك",
            "When you become the responsible person of a letter.", "عند تعيينك مسؤولًا عن مراسلة.", Both),
        C(NotificationTypes.CorrespondenceUnassigned, "A letter was taken from you", "سحب مراسلة منك",
            "When a letter you were responsible for is given to someone else.", "عند إسناد مراسلة كنت مسؤولًا عنها إلى شخص آخر.", InApp),
        C(NotificationTypes.CorrespondenceApprovalRequested, "Letter waiting for your approval", "مراسلة بانتظار اعتمادك",
            "When you are chosen to approve a letter.", "عند اختيارك لاعتماد مراسلة.", Both, high: true),
        C(NotificationTypes.CorrespondenceApproved, "Letter approved", "اعتماد مراسلة",
            "When a letter you registered or are responsible for is approved.", "عند اعتماد مراسلة سجلتها أو أنت المسؤول عنها.", Both),
        C(NotificationTypes.CorrespondenceReturned, "Letter returned for changes", "إعادة مراسلة للتعديل",
            "When the approver returns a letter of yours, with a note.", "عند إعادة المعتمد مراسلة تخصك مع ملاحظة.", Both, high: true),
        C(NotificationTypes.CorrespondenceRecalled, "Letter taken back", "استرجاع مراسلة",
            "When a letter waiting for your approval is taken back.", "عند استرجاع مراسلة كانت بانتظار اعتمادك.", InApp),
        C(NotificationTypes.CorrespondenceAnswered, "Your letter was answered", "تم الرد على مراسلتك",
            "When someone else sends the reply to a letter you are responsible for.", "عند إرسال غيرك الرد على مراسلة أنت المسؤول عنها.", InApp),
        C(NotificationTypes.CorrespondenceDueSoon, "Reply due soon", "موعد رد يقترب",
            "A few working days before a reply you are responsible for is due.", "قبل موعد رد أنت المسؤول عنه بأيام عمل قليلة.", InApp),
        C(NotificationTypes.CorrespondenceOverdue, "Reply overdue", "رد متأخر",
            "When a reply you are responsible for passes its date.", "عند تجاوز رد أنت المسؤول عنه موعده.", Both, high: true),
        C(NotificationTypes.CorrespondenceCancelled, "Letter cancelled", "إلغاء مراسلة",
            "When a letter you handle or approve is cancelled.", "عند إلغاء مراسلة تعالجها أو تعتمدها.", InApp),

        D(NotificationTypes.DocumentVersionAdded, "New version of a document", "إصدار جديد من مستند",
            "When someone else adds a version to a document you added.", "عند إضافة غيرك إصدارًا إلى مستند أضفته.", InApp),
        D(NotificationTypes.DocumentApproved, "Document version approved", "اعتماد إصدار من مستند",
            "When a version you uploaded is marked as approved.", "عند اعتماد إصدار رفعته.", InApp),
        D(NotificationTypes.DocumentHoldPlaced, "Legal hold placed", "وضع الحجز النظامي",
            "When a document you added is put under legal hold.", "عند وضع الحجز النظامي على مستند أضفته.", InApp),
        D(NotificationTypes.DocumentHoldReleased, "Legal hold released", "رفع الحجز النظامي",
            "When the legal hold on a document you added is released.", "عند رفع الحجز النظامي عن مستند أضفته.", InApp),
        D(NotificationTypes.DocumentPersonAdded, "Access to a document", "منحك حق الاطلاع على مستند",
            "When you are given access to a document.", "عند منحك حق الاطلاع على مستند.", Both),
    ];

    private static NotificationTypeDefinition D(string key, string en, string ar, string descEn, string descAr,
        NotificationChannel defaultOn) =>
        new(key, NotificationCategories.Documents, en, ar, descEn, descAr, Both, defaultOn, None,
            NotificationAudience.Personal, NotifyActor: false, IsHighPriority: false, Throttle: null);

    private static NotificationTypeDefinition C(string key, string en, string ar, string descEn, string descAr,
        NotificationChannel defaultOn, bool high = false) =>
        new(key, NotificationCategories.Correspondence, en, ar, descEn, descAr, Both, defaultOn, None,
            NotificationAudience.Personal, NotifyActor: false, IsHighPriority: high, Throttle: null);

    private static NotificationTypeDefinition R(string key, string en, string ar, string descEn, string descAr,
        NotificationChannel defaultOn, bool high = false) =>
        new(key, NotificationCategories.Reports, en, ar, descEn, descAr, Both, defaultOn, None,
            NotificationAudience.Personal, NotifyActor: false, IsHighPriority: high, Throttle: null);

    private static NotificationTypeDefinition P(string key, string en, string ar, string descEn, string descAr,
        NotificationChannel channels, NotificationChannel defaultOn) =>
        new(key, NotificationCategories.Performance, en, ar, descEn, descAr, channels, defaultOn, NotificationChannel.None,
            NotificationAudience.Personal, NotifyActor: false, IsHighPriority: false, Throttle: null);

    private static NotificationTypeDefinition T(string key, string en, string ar, string descEn, string descAr,
        NotificationChannel defaultOn, TimeSpan? throttle, bool high = false) =>
        new(key, NotificationCategories.Tasks, en, ar, descEn, descAr, Both, defaultOn, None,
            NotificationAudience.Personal, NotifyActor: false, IsHighPriority: high, Throttle: throttle);

    private static NotificationTypeDefinition I(string key, string en, string ar, string descEn, string descAr,
        NotificationChannel defaultOn) =>
        new(key, NotificationCategories.Inbox, en, ar, descEn, descAr, Both, defaultOn, None,
            NotificationAudience.Personal, NotifyActor: false, IsHighPriority: false, Throttle: null);

    private static NotificationTypeDefinition W(string key, string en, string ar, string descEn, string descAr,
        NotificationChannel defaultOn, TimeSpan? throttle, bool high = false) =>
        new(key, NotificationCategories.WorkItems, en, ar, descEn, descAr, Both, defaultOn, None,
            NotificationAudience.Personal, NotifyActor: false, IsHighPriority: high, Throttle: throttle);

    private static readonly Dictionary<string, NotificationTypeDefinition> ByKey = All.ToDictionary(t => t.Key, StringComparer.Ordinal);

    public static NotificationTypeDefinition Get(string key) => ByKey[key];

    public static bool TryGet(string? key, out NotificationTypeDefinition definition)
    {
        definition = null!;
        return key is not null && ByKey.TryGetValue(key, out definition!);
    }
}
