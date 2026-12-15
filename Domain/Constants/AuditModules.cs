namespace Domain.Constants;

public static class AuditModules
{
    public const string Identity = "Identity";
    public const string JobTitles = "JobTitles";
    public const string Availability = "Availability";
    public const string Configuration = "Configuration";
    public const string Audit = "Audit";
    public const string Notifications = "Notifications";

    public static IReadOnlyList<string> All { get; } = [Identity, JobTitles, Availability, Configuration, Audit, Notifications];

    public static string LabelEn(string module) => module switch
    {
        Identity => "Users and security",
        JobTitles => "Job titles",
        Availability => "Availability",
        Configuration => "Configuration lists",
        Audit => "Audit",
        Notifications => "Notifications",
        _ => module,
    };

    public static string LabelAr(string module) => module switch
    {
        Identity => "المستخدمون والأمان",
        JobTitles => "المسميات الوظيفية",
        Availability => "التوفر",
        Configuration => "قوائم الإعدادات",
        Audit => "التدقيق",
        Notifications => "الإشعارات",
        _ => module,
    };
}
