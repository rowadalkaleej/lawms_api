namespace Domain.Entities;

/// <summary>One value of an admin-managed configuration list (feature 03, 03-design §6). Never deleted.</summary>
public sealed class LookupItem : Entity, IAuditable
{
    public string ListKey { get; private set; } = string.Empty;
    public string Code { get; private set; } = string.Empty;
    public string NameEn { get; private set; } = string.Empty;
    public string NameAr { get; private set; } = string.Empty;
    public string? Color { get; private set; }
    public int SortOrder { get; private set; }
    public bool IsSystem { get; private set; }

    private LookupItem() { }

    public static LookupItem Create(string listKey, string code, string nameEn, string nameAr, string? color, int sortOrder,
        bool isSystem = false) => new()
    {
        ListKey = listKey,
        Code = code,
        NameEn = nameEn.Trim(),
        NameAr = nameAr.Trim(),
        Color = string.IsNullOrWhiteSpace(color) ? null : color.Trim().ToUpperInvariant(),
        SortOrder = sortOrder,
        IsSystem = isSystem,
    };

    public void Update(string nameEn, string nameAr, string? color)
    {
        NameEn = nameEn.Trim();
        NameAr = nameAr.Trim();
        Color = string.IsNullOrWhiteSpace(color) ? null : color.Trim().ToUpperInvariant();
        Touch();
    }

    public void SetSortOrder(int sortOrder) { SortOrder = sortOrder; Touch(); }

    public void Activate() => SetActive(true);

    public void Deactivate() => SetActive(false);
}
