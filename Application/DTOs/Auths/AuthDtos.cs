namespace Application.DTOs.Auths;

public sealed record LoginRequest(string Email, string Password);

public sealed record ForgotPasswordRequest(string Email);

public sealed record ResetPasswordRequest(string Email, string Token, string NewPassword);

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

public sealed record UpdateMyProfileRequest(
    string FirstNameEn, string LastNameEn, string FirstNameAr, string LastNameAr,
    string PreferredLanguage, string? PhoneNumber);

public sealed record RoleSummary(Guid Id, string Name, string NameEn, string NameAr);

public sealed record MeResponse(
    Guid Id,
    string Email,
    string FirstNameEn,
    string LastNameEn,
    string FirstNameAr,
    string LastNameAr,
    string? JobTitleEn,
    string? JobTitleAr,
    string? PhoneNumber,
    string PreferredLanguage,
    IReadOnlyList<RoleSummary> Roles,
    IReadOnlyList<string> Permissions,
    bool MustChangePassword,
    DateTime? LastLoginAt,
    string? Gender = null,
    string? PhotoVersion = null,
    Guid? JobTitleId = null,
    bool IsAvailable = true,
    DateOnly? AvailableFrom = null,
    int SupervisesCount = 0,
    int UnreadNotifications = 0);

/// <summary>Body of login / refresh / change-password. The refresh token is never in the body (R8).</summary>
public sealed record AuthResponse(
    string AccessToken,
    DateTime AccessTokenExpiresAt,
    DateTime SessionExpiresAt,
    bool MustChangePassword,
    MeResponse User);

public sealed record SessionItem(
    Guid FamilyId,
    DateTime CreatedAt,
    DateTime LastUsedAt,
    DateTime ExpiresAt,
    string? Ip,
    string? UserAgent,
    bool IsCurrent);

/// <summary>Answer to an upload: the new version to put in image URLs (feature 02, 05-api).</summary>
public sealed record PhotoVersionResponse(string PhotoVersion);

/// <summary>A picture file ready to stream: content, media type and its ETag (version + size).</summary>
public sealed record UserPhotoContent(Stream Content, string ContentType, string ETag);
