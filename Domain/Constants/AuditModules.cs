namespace Domain.Constants;

public static class AuditModules
{
    public const string Identity = "Identity";
    public const string JobTitles = "JobTitles";
    public const string Availability = "Availability";
    public const string Configuration = "Configuration";
    public const string Audit = "Audit";

    public static IReadOnlyList<string> All { get; } = [Identity, JobTitles, Availability, Configuration, Audit];
}
