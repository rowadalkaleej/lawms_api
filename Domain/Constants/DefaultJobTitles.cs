namespace Domain.Constants;

/// <summary>
/// The 7 default job titles and their roles (feature 03, 03-design §3.2, Q5). Created at startup when missing
/// (by code), never updated afterwards.
/// </summary>
public static class DefaultJobTitles
{
    public sealed record Definition(string Code, string NameEn, string NameAr, int SortOrder, IReadOnlyList<string> Roles);

    public static IReadOnlyList<Definition> All { get; } =
    [
        new("legal_department_manager", "Legal Department Manager", "مدير الإدارة القانونية", 10,
            [DefaultRoles.Manager, DefaultRoles.Approver]),
        new("supervisor", "Supervisor", "مشرف", 20, [DefaultRoles.Leader, DefaultRoles.Reviewer]),
        new("senior_legal_consultant", "Senior Legal Consultant", "مستشار قانوني أول", 30,
            [DefaultRoles.Employee, DefaultRoles.Reviewer]),
        new("legal_specialist", "Legal Specialist", "أخصائي قانوني", 40, [DefaultRoles.Employee]),
        new("legal_assistant", "Legal Assistant", "مساعد قانوني", 50, [DefaultRoles.Employee]),
        new("systems_administrator", "Systems Administrator", "مسؤول الأنظمة", 60, [DefaultRoles.Admin]),
        new("executive_advisor", "Executive Office Advisor", "مستشار مكتب الرئيس التنفيذي", 70, [DefaultRoles.Viewer]),
    ];
}
