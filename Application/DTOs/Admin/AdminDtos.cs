using Application.DTOs.Auths;

namespace Application.DTOs.Admin;

// Users (05-api §2)
public sealed record UserListItem(
    Guid Id, string Email, string FullNameEn, string FullNameAr, string? JobTitleEn, string? JobTitleAr,
    IReadOnlyList<RoleSummary> Roles, bool IsActive, bool IsLockedOut, DateTime? LastLoginAt,
    string? Gender = null, string? PhotoVersion = null,
    Guid? JobTitleId = null, bool IsAvailable = true, DateOnly? AvailableFrom = null);

public sealed record UserDetail(
    Guid Id, string Email, string FullNameEn, string FullNameAr, string? JobTitleEn, string? JobTitleAr,
    IReadOnlyList<RoleSummary> Roles, bool IsActive, bool IsLockedOut, DateTime? LastLoginAt,
    string FirstNameEn, string LastNameEn, string FirstNameAr, string LastNameAr, string? PhoneNumber,
    string PreferredLanguage, bool MustChangePassword, DateTime CreatedAt, DateTimeOffset? LockoutEnd,
    string? Gender = null, string? PhotoVersion = null,
    Guid? JobTitleId = null, bool IsAvailable = true, DateOnly? AvailableFrom = null);

public sealed record UserListQueryParameters(
    int Page = 1, int PageSize = 20, string? Search = null, Guid? RoleId = null, bool? IsActive = null, string? Sort = null,
    Guid? JobTitleId = null, bool? IsAvailable = null);

public sealed record CreateUserRequest(
    string Email, string FirstNameEn, string LastNameEn, string FirstNameAr, string LastNameAr,
    Guid? JobTitleId, string? PhoneNumber, string PreferredLanguage,
    IReadOnlyList<Guid> RoleIds, string? Password, bool SendWelcomeEmail, string? Gender = null);

/// <summary><see cref="TemporaryPassword"/> is returned once, only when the API generated it.</summary>
public sealed record CreateUserResponse(Guid Id, string? TemporaryPassword);

public sealed record UpdateUserRequest(
    string FirstNameEn, string LastNameEn, string FirstNameAr, string LastNameAr,
    Guid? JobTitleId, string? PhoneNumber, string PreferredLanguage, string? Gender = null);

public sealed record AdminResetPasswordRequest(string? NewPassword);

public sealed record AdminResetPasswordResponse(string? TemporaryPassword);

public sealed record SetUserRolesRequest(IReadOnlyList<Guid> RoleIds);

/// <summary>A role of a user and where it comes from: <c>direct</c> (given by hand) or <c>job_title</c> (feature 03).</summary>
public sealed record UserRoleItem(Guid Id, string Name, string NameEn, string NameAr, string Source);

// Roles (05-api §3)
public sealed record RoleListItem(
    Guid Id, string Name, string NameEn, string NameAr, string? DescriptionEn, string? DescriptionAr,
    bool IsSystem, bool IsActive, int MemberCount, int PermissionCount);

public sealed record RoleDetail(
    Guid Id, string Name, string NameEn, string NameAr, string? DescriptionEn, string? DescriptionAr,
    bool IsSystem, bool IsActive, int MemberCount, int PermissionCount, IReadOnlyList<string> Permissions);

public sealed record CreateRoleRequest(
    string Name, string NameEn, string NameAr, string? DescriptionEn, string? DescriptionAr, IReadOnlyList<string> Permissions);

public sealed record CreatedResponse(Guid Id);

public sealed record UpdateRoleRequest(string NameEn, string NameAr, string? DescriptionEn, string? DescriptionAr, bool IsActive);

public sealed record SetRolePermissionsRequest(IReadOnlyList<string> Permissions);

// Permissions (05-api §4)
/// <summary><c>IsProtected</c>: belongs to a system role and can't be given or taken (feature 11, 09 FA3).</summary>
public sealed record PermissionItem(string Key, string NameEn, string NameAr, string? DescriptionEn, string? DescriptionAr, bool IsProtected = false);

public sealed record PermissionGroup(string Group, string NameEn, string NameAr, IReadOnlyList<PermissionItem> Permissions);

public sealed record PermissionMatrix(
    IReadOnlyList<RoleSummary> Roles, IReadOnlyList<PermissionGroup> Groups, IReadOnlyDictionary<Guid, IReadOnlyList<string>> Grants);

public sealed record MatrixCellRequest(Guid RoleId, string Permission, bool Granted);

public sealed record PermissionSourceItem(string Permission, IReadOnlyList<string> Via);

public sealed record EffectivePermissions(IReadOnlyList<string> Permissions, IReadOnlyList<PermissionSourceItem> Sources);

/// <summary>A person shown by name; <see cref="Gender"/> and <see cref="PhotoVersion"/> let screens show the avatar (feature 02).</summary>
public sealed record UserReference(Guid Id, string FullNameEn, string FullNameAr, string? Gender = null, string? PhotoVersion = null);

public sealed record PermissionOverrideItem(
    Guid Id, string Permission, bool IsGranted, string? Reason, UserReference GrantedBy, DateTime? ExpiresAt, DateTime CreatedAt);

public sealed record OverrideRequest(string Permission, bool IsGranted, string Reason, DateTime? ExpiresAt);
