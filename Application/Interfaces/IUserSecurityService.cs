using Domain.Enums;

namespace Application.Interfaces;

/// <summary>
/// Makes permission / status changes take effect: bumps security stamps (kills live access tokens
/// via the stamp check, 03-design §4.3) and revokes sessions (R12).
/// </summary>
public interface IUserSecurityService
{
    Task InvalidateTokensAsync(Guid userId, CancellationToken ct = default);
    Task InvalidateTokensForRoleMembersAsync(Guid roleId, CancellationToken ct = default);
    Task RevokeAllSessionsAsync(Guid userId, SessionRevokeReason reason, Guid? exceptSessionId = null, CancellationToken ct = default);

    /// <summary>True when at least one active user can still manage the permission matrix.</summary>
    Task<bool> AnyAdministratorLeftAsync(CancellationToken ct = default);
}
