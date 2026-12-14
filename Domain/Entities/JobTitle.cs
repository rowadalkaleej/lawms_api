namespace Domain.Entities;

/// <summary>
/// A job title from the managed list (feature 03). Each title carries roles (<see cref="JobTitleRole"/>);
/// giving a user the title gives them those roles.
/// </summary>
public sealed class JobTitle : Entity, IAuditable
{
    public string Code { get; private set; } = string.Empty;
    public string NameEn { get; private set; } = string.Empty;
    public string NameAr { get; private set; } = string.Empty;
    public string? DescriptionEn { get; private set; }
    public string? DescriptionAr { get; private set; }
    public bool IsSystem { get; private set; }
    public int SortOrder { get; private set; }

    private JobTitle() { }

    public static JobTitle Create(string code, string nameEn, string nameAr, string? descriptionEn, string? descriptionAr,
        int sortOrder, bool isSystem = false) => new()
    {
        Code = code,
        NameEn = nameEn.Trim(),
        NameAr = nameAr.Trim(),
        DescriptionEn = Clean(descriptionEn),
        DescriptionAr = Clean(descriptionAr),
        SortOrder = sortOrder,
        IsSystem = isSystem,
    };

    public void Update(string nameEn, string nameAr, string? descriptionEn, string? descriptionAr)
    {
        NameEn = nameEn.Trim();
        NameAr = nameAr.Trim();
        DescriptionEn = Clean(descriptionEn);
        DescriptionAr = Clean(descriptionAr);
        Touch();
    }

    public void SetSortOrder(int sortOrder) { SortOrder = sortOrder; Touch(); }

    public void Activate() => SetActive(true);

    public void Deactivate() => SetActive(false);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>One role given by a job title.</summary>
public sealed class JobTitleRole
{
    public Guid JobTitleId { get; private set; }
    public Guid RoleId { get; private set; }

    private JobTitleRole() { }

    public static JobTitleRole Create(Guid jobTitleId, Guid roleId) => new() { JobTitleId = jobTitleId, RoleId = roleId };
}
