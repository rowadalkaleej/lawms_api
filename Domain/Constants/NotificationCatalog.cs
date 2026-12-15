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
}

public static class NotificationCategories
{
    public const string AccountSecurity = "account_security";
    public const string Access = "access";
    public const string Availability = "availability";
    public const string Audit = "audit";
    public const string ActionRequired = "action_required";

    public sealed record Definition(string Key, string NameEn, string NameAr, int Order);

    public static IReadOnlyList<Definition> All { get; } =
    [
        new(ActionRequired, "Action required", "بانتظار إجرائك", 10),
        new(AccountSecurity, "Account & security", "الحساب والأمان", 20),
        new(Access, "Access", "الصلاحيات", 30),
        new(Availability, "Availability", "التوفر", 40),
        new(Audit, "Audit", "التدقيق", 50),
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
    ];

    private static readonly Dictionary<string, NotificationTypeDefinition> ByKey = All.ToDictionary(t => t.Key, StringComparer.Ordinal);

    public static NotificationTypeDefinition Get(string key) => ByKey[key];

    public static bool TryGet(string? key, out NotificationTypeDefinition definition)
    {
        definition = null!;
        return key is not null && ByKey.TryGetValue(key, out definition!);
    }
}
