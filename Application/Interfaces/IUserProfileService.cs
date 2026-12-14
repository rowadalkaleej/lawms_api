using Application.DTOs.Auths;

namespace Application.Interfaces;

public interface IUserProfileService
{
    Task<MeResponse?> GetMeAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Own profile only: names, language, phone. Job title, roles and status are admin-only.</summary>
    Task<Result> UpdateMeAsync(Guid userId, UpdateMyProfileRequest request, CancellationToken ct = default);
}
