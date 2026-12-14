namespace Domain.Entities;

public sealed class ApplicationUser : IdentityUser<Guid>, IAuditable
{
    public string FirstNameEn { get; private set; } = string.Empty;
    public string LastNameEn { get; private set; } = string.Empty;
    public string FirstNameAr { get; private set; } = string.Empty;
    public string LastNameAr { get; private set; } = string.Empty;
    public string? JobTitleEn { get; private set; }
    public string? JobTitleAr { get; private set; }
    public string PreferredLanguage { get; private set; } = Languages.Arabic;
    /// <summary>Set by an administrator (feature 02, Q3/Q4); null for accounts created before it existed.</summary>
    public Gender? Gender { get; private set; }
    public bool MustChangePassword { get; private set; } = true;
    public DateTime? LastLoginAtUtc { get; private set; }
    public DateTime? PasswordChangedAtUtc { get; private set; }

    public bool IsActive { get; private set; } = true;
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }
    public Guid? CreatedById { get; private set; }

    public string FullNameEn => $"{FirstNameEn} {LastNameEn}".Trim();
    public string FullNameAr => $"{FirstNameAr} {LastNameAr}".Trim();

    private ApplicationUser() { }

    public static ApplicationUser Create(
        string email,
        string firstNameEn,
        string lastNameEn,
        string firstNameAr,
        string lastNameAr,
        string? jobTitleEn,
        string? jobTitleAr,
        string preferredLanguage,
        string? phoneNumber,
        Guid? createdById,
        Gender? gender = null)
    {
        var normalizedEmail = email.Trim();
        return new ApplicationUser
        {
            Id = Guid.CreateVersion7(),
            UserName = normalizedEmail,
            Email = normalizedEmail,
            EmailConfirmed = true,          // accounts are created by an administrator
            PhoneNumber = phoneNumber,
            FirstNameEn = firstNameEn.Trim(),
            LastNameEn = lastNameEn.Trim(),
            FirstNameAr = firstNameAr.Trim(),
            LastNameAr = lastNameAr.Trim(),
            JobTitleEn = jobTitleEn?.Trim(),
            JobTitleAr = jobTitleAr?.Trim(),
            PreferredLanguage = preferredLanguage,
            Gender = gender,
            MustChangePassword = true,
            LockoutEnabled = true,
            IsActive = true,
            CreatedAtUtc = DateTime.UtcNow,
            CreatedById = createdById,
            SecurityStamp = Guid.NewGuid().ToString("N"),
            ConcurrencyStamp = Guid.NewGuid().ToString("N"),
        };
    }

    public void UpdateProfile(
        string firstNameEn, string lastNameEn, string firstNameAr, string lastNameAr,
        string? jobTitleEn, string? jobTitleAr, string preferredLanguage, string? phoneNumber, Gender? gender = null)
    {
        if (gender is not null)
            Gender = gender;
        FirstNameEn = firstNameEn.Trim();
        LastNameEn = lastNameEn.Trim();
        FirstNameAr = firstNameAr.Trim();
        LastNameAr = lastNameAr.Trim();
        JobTitleEn = jobTitleEn?.Trim();
        JobTitleAr = jobTitleAr?.Trim();
        PreferredLanguage = preferredLanguage;
        PhoneNumber = phoneNumber;
        Touch();
    }

    public void UpdateOwnProfile(
        string firstNameEn, string lastNameEn, string firstNameAr, string lastNameAr,
        string preferredLanguage, string? phoneNumber)
    {
        FirstNameEn = firstNameEn.Trim();
        LastNameEn = lastNameEn.Trim();
        FirstNameAr = firstNameAr.Trim();
        LastNameAr = lastNameAr.Trim();
        PreferredLanguage = preferredLanguage;
        PhoneNumber = phoneNumber;
        Touch();
    }

    public void Activate() { IsActive = true; Touch(); }

    public void Deactivate() { IsActive = false; Touch(); }

    public void RequirePasswordChange() { MustChangePassword = true; Touch(); }

    public void PasswordChanged()
    {
        MustChangePassword = false;
        PasswordChangedAtUtc = DateTime.UtcNow;
        Touch();
    }

    public void RecordLogin() => LastLoginAtUtc = DateTime.UtcNow;

    private void Touch() => UpdatedAtUtc = DateTime.UtcNow;
}

public static class Languages
{
    public const string Arabic = "ar";
    public const string English = "en";

    public static bool IsSupported(string? value) => value is Arabic or English;
}
