namespace Domain.Constants;

/// <summary>
/// Admin-managed configuration lists (feature 03, 03-design §6). The list keys are fixed in code; the values
/// are data, created from these defaults when missing and edited by administrators afterwards.
/// </summary>
public static class LookupLists
{
    public const string WorkItemCategories = "work_item_categories";
    public const string TaskTypes = "task_types";
    public const string ReportTypes = "report_types";
    public const string DocumentCategories = "document_categories";
    public const string RequestingDepartments = "requesting_departments";

    public sealed record DefaultValue(string Code, string NameEn, string NameAr);

    public sealed record ListDefinition(string Key, string NameEn, string NameAr, IReadOnlyList<DefaultValue> Defaults);

    private static ListDefinition L(string key, string en, string ar, params (string Code, string En, string Ar)[] values) =>
        new(key, en, ar, [.. values.Select(v => new DefaultValue(v.Code, v.En, v.Ar))]);

    public static IReadOnlyList<ListDefinition> All { get; } =
    [
        L(WorkItemCategories, "Work item categories", "تصنيفات موضوعات العمل",
            ("legal", "Legal Issue", "مسألة قانونية"), ("contract", "Contract Review", "مراجعة عقد"),
            ("investigation", "Investigation", "تحقيق"), ("consultation", "Consultation", "استشارة"),
            ("complaint", "Complaint", "شكوى"), ("case", "Case Follow-up", "متابعة قضية"),
            ("admin", "Administrative Work", "عمل إداري"), ("research", "Legal Research", "بحث قانوني"),
            ("general", "General", "عام")),
        L(TaskTypes, "Task types", "أنواع المهام",
            ("review", "Review", "مراجعة"), ("research", "Research", "بحث"), ("drafting", "Drafting", "صياغة"),
            ("preparation", "Preparation", "تحضير"), ("followup", "Follow-up", "متابعة"), ("admin", "Administrative", "إداري")),
        L(ReportTypes, "Report types", "أنواع التقارير",
            ("general", "General Report", "تقرير عام"), ("legal", "Legal Report", "تقرير قانوني"),
            ("opinion", "Legal Opinion", "رأي قانوني"), ("incident", "Incident Report", "تقرير حادثة"),
            ("investigation", "Investigation Report", "تقرير تحقيق"), ("progress", "Progress Report", "تقرير إنجاز"),
            ("periodic", "Periodic Report", "تقرير دوري"), ("final", "Final Report", "تقرير نهائي"),
            ("memo", "Memorandum", "مذكرة")),
        L(DocumentCategories, "Document categories", "تصنيفات المستندات",
            ("agreement", "Agreements", "اتفاقيات"), ("letter", "Letters", "خطابات"), ("evidence", "Evidence", "أدلة"),
            ("memo", "Memorandums", "مذكرات"), ("form", "Forms", "نماذج"), ("other", "Other", "أخرى")),
        L(RequestingDepartments, "Requesting departments", "الجهات الطالبة",
            ("procurement", "Procurement", "المشتريات"), ("hr", "Human Resources", "الموارد البشرية"),
            ("finance", "Finance", "المالية"), ("operations", "Operations", "العمليات"), ("it", "IT", "تقنية المعلومات"),
            ("executive_office", "Executive Office", "مكتب الرئيس التنفيذي"), ("real_estate", "Real Estate", "العقارات")),
    ];

    private static readonly Dictionary<string, ListDefinition> ByKey = All.ToDictionary(l => l.Key, StringComparer.Ordinal);

    public static bool Exists(string? key) => key is not null && ByKey.ContainsKey(key);

    public static ListDefinition Get(string key) => ByKey[key];
}
