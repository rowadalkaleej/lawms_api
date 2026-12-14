namespace Infrastructure.Persistence.Seeding;

/// <summary>
/// Default roles for local development only (03-design §5). Lives in appsettings.Development.json;
/// never applied outside the Development environment. No users are ever seeded.
/// </summary>
public sealed class DevelopmentSeedOptions
{
    public const string SectionName = "DevelopmentSeed";

    public bool Enabled { get; init; }
    public List<SeedRole> Roles { get; init; } = [];
}

public sealed class SeedRole
{
    public string Name { get; init; } = string.Empty;
    public string NameEn { get; init; } = string.Empty;
    public string NameAr { get; init; } = string.Empty;
    public string? DescriptionEn { get; init; }
    public string? DescriptionAr { get; init; }
    public bool IsSystem { get; init; }
    public int SortOrder { get; init; }
    public List<string> Permissions { get; init; } = [];
}
