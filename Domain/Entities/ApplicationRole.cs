namespace Domain.Entities;

public sealed class ApplicationRole : IdentityRole<Guid>, IAuditable
{
    public string NameEn { get; private set; } = string.Empty;
    public string NameAr { get; private set; } = string.Empty;
    public string? DescriptionEn { get; private set; }
    public string? DescriptionAr { get; private set; }

    /// <summary>System roles cannot be deleted or have their key renamed. Set only by the owner's seed.</summary>
    public bool IsSystem { get; private set; }
    public int SortOrder { get; private set; }

    public bool IsActive { get; private set; } = true;
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }

    private ApplicationRole() { }

    public static ApplicationRole Create(
        string name, string nameEn, string nameAr, string? descriptionEn, string? descriptionAr, int sortOrder = 0, bool isSystem = false) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            Name = name,
            NormalizedName = name.ToUpperInvariant(),
            NameEn = nameEn.Trim(),
            NameAr = nameAr.Trim(),
            DescriptionEn = descriptionEn?.Trim(),
            DescriptionAr = descriptionAr?.Trim(),
            SortOrder = sortOrder,
            IsSystem = isSystem,
            IsActive = true,
            CreatedAtUtc = DateTime.UtcNow,
            ConcurrencyStamp = Guid.NewGuid().ToString("N"),
        };

    public void UpdateLabels(string nameEn, string nameAr, string? descriptionEn, string? descriptionAr, bool isActive)
    {
        NameEn = nameEn.Trim();
        NameAr = nameAr.Trim();
        DescriptionEn = descriptionEn?.Trim();
        DescriptionAr = descriptionAr?.Trim();
        IsActive = isActive;
        UpdatedAtUtc = DateTime.UtcNow;
    }
}
