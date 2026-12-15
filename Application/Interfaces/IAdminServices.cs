using Application.Abstractions.Pagination;
using Application.DTOs.Admin;
using Application.DTOs.Auths;
using Application.DTOs.Employees;

namespace Application.Interfaces;

/// <summary>
/// Administration of users, roles and the permission matrix. Implementations enforce the guard
/// rails (self-modification, last administrator, system roles, roles with members), bump security
/// stamps of affected users and write audit rows (03-design §4.2, §4.3, §6).
/// </summary>
public interface IUserAdminService
{
    Task<PagedResult<UserListItem>> GetUsersAsync(UserListQueryParameters query, CancellationToken ct = default);
    Task<Result<UserDetail>> GetUserAsync(Guid userId, CancellationToken ct = default);
    Task<Result<CreateUserResponse>> CreateUserAsync(CreateUserRequest request, CancellationToken ct = default);
    Task<Result> UpdateUserAsync(Guid userId, UpdateUserRequest request, CancellationToken ct = default);
    Task<Result> SetActiveAsync(Guid userId, bool isActive, CancellationToken ct = default);
    Task<Result> UnlockAsync(Guid userId, CancellationToken ct = default);
    Task<Result<AdminResetPasswordResponse>> ResetPasswordAsync(Guid userId, string? newPassword, CancellationToken ct = default);
    Task<Result<IReadOnlyList<UserRoleItem>>> GetUserRolesAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Body = the person's <b>direct</b> roles; roles from the job title stay (feature 03, 05-api §2).</summary>
    Task<Result> SetUserRolesAsync(Guid userId, IReadOnlyList<Guid> roleIds, CancellationToken ct = default);

    /// <summary>Roles that would be added / removed if the person got this job title (nothing saved).</summary>
    Task<Result<UserRoleChange>> PreviewJobTitleAsync(Guid userId, Guid? jobTitleId, CancellationToken ct = default);
}

public interface IRoleAdminService
{
    Task<IReadOnlyList<RoleListItem>> GetRolesAsync(CancellationToken ct = default);
    Task<Result<RoleDetail>> GetRoleAsync(Guid roleId, CancellationToken ct = default);
    Task<Result<CreatedResponse>> CreateRoleAsync(CreateRoleRequest request, CancellationToken ct = default);
    Task<Result> UpdateRoleAsync(Guid roleId, UpdateRoleRequest request, CancellationToken ct = default);
    Task<Result> DeleteRoleAsync(Guid roleId, CancellationToken ct = default);
    Task<Result> SetRolePermissionsAsync(Guid roleId, IReadOnlyList<string> permissions, CancellationToken ct = default);
}

public interface IPermissionAdminService
{
    IReadOnlyList<PermissionGroup> GetCatalog();
    Task<PermissionMatrix> GetMatrixAsync(CancellationToken ct = default);
    Task<Result> SetMatrixCellAsync(MatrixCellRequest request, CancellationToken ct = default);
    Task<Result<EffectivePermissions>> GetEffectiveAsync(Guid userId, CancellationToken ct = default);
    Task<Result<IReadOnlyList<PermissionOverrideItem>>> GetOverridesAsync(Guid userId, CancellationToken ct = default);
    Task<Result<CreatedResponse>> CreateOverrideAsync(Guid userId, OverrideRequest request, CancellationToken ct = default);
    Task<Result> RevokeOverrideAsync(Guid userId, Guid overrideId, CancellationToken ct = default);
}
