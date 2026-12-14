namespace Domain.Entities;

/// <summary>User gender (feature 02, Q3). Stored as smallint: 1 = male, 2 = female. Picks the default avatar.</summary>
public enum Gender : short
{
    Male = 1,
    Female = 2,
}

/// <summary>API spelling of <see cref="Gender"/>: lowercase strings, like <see cref="Languages"/>.</summary>
public static class Genders
{
    public const string Male = "male";
    public const string Female = "female";

    public static bool IsSupported(string? value) => value is Male or Female;

    public static Gender? Parse(string? value) => value switch
    {
        Male => Gender.Male,
        Female => Gender.Female,
        _ => null,
    };

    public static string? ToApi(Gender? gender) => gender switch
    {
        Gender.Male => Male,
        Gender.Female => Female,
        _ => null,
    };
}
