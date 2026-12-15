using Domain.Entities;

namespace Application.Abstractions.Authentication;

public enum PasswordConfirmationResult
{
    Confirmed,
    Wrong,
    LockedOut,
}

/// <summary>
/// Step-up check for dangerous actions (11 §6): the signed-in user re-enters their password. Wrong passwords count
/// toward the sign-in lockout with the same effects as sign-in (sessions revoked, AccountLocked notification, audit).
/// </summary>
public interface IPasswordConfirmation
{
    Task<PasswordConfirmationResult> ConfirmAsync(Guid userId, string password, CancellationToken ct = default);

    /// <summary>Counts one wrong password; returns true when this locked the account (and applied the lockout effects).</summary>
    Task<bool> RegisterFailureAsync(ApplicationUser user, CancellationToken ct = default);
}
