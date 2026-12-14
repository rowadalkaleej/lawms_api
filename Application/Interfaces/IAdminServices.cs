using Application.Abstractions.Pagination;
using Application.DTOs.Admin;
using Application.DTOs.Auths;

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
    Task<Result<IReadOnlyList<RoleSummary>>> GetUserRolesAsync(Guid userId, CancellationToken ct = default);
    Task<Result> SetUserRolesAsync(Guid userId, IReadOnlyList<Guid> roleIds, CancellationToken ct = default);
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
