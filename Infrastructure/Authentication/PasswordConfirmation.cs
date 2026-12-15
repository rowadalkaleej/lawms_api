using Application.Abstractions.Authentication;
using Application.Abstractions.Notifications;
using Application.Interfaces;

namespace Infrastructure.Authentication;

/// <summary>The wrong-password branch of sign-in, shared with step-up checks (11 §6).</summary>
internal sealed class PasswordConfirmation(
    UserManager<ApplicationUser> userManager,
    IUserSecurityService security,
    INotificationPublisher notifications,
    IAuditService audit) : IPasswordConfirmation
{
    public async Task<PasswordConfirmationResult> ConfirmAsync(Guid userId, string password, CancellationToken ct = default)
    {
        var user = await userManager.FindByIdAsync(userId.ToString());
        if (user is null || !user.IsActive || await userManager.IsLockedOutAsync(user))
            return PasswordConfirmationResult.LockedOut;
        if (string.IsNullOrEmpty(password) || password.Length > 256 || !await userManager.CheckPasswordAsync(user, password))
            return await RegisterFailureAsync(user, ct) ? PasswordConfirmationResult.LockedOut : PasswordConfirmationResult.Wrong;
        await userManager.ResetAccessFailedCountAsync(user);
        return PasswordConfirmationResult.Confirmed;
    }

    public async Task<bool> RegisterFailureAsync(ApplicationUser user, CancellationToken ct = default)
    {
        await userManager.AccessFailedAsync(user);
        if (!await userManager.IsLockedOutAsync(user))
            return false;

        // Lockout revokes every session (R12, R20).
        await security.RevokeAllSessionsAsync(user.Id, SessionRevokeReason.LockedOut, ct: ct);
        var minutes = (int)Math.Ceiling(userManager.Options.Lockout.DefaultLockoutTimeSpan.TotalMinutes);
        notifications.Publish(new NotificationRequest(NotificationTypes.AccountLocked, RecipientSpec.User(user.Id), user.Id,
            new NotificationSubject("user", user.Id.ToString()),
            new Dictionary<string, string> { ["minutes"] = minutes.ToString(System.Globalization.CultureInfo.InvariantCulture) }));
        await audit.LogAsync(AuditAction.LockedOut, AuditOutcome.Failure, "User", user.Id.ToString(),
            "Account locked after repeated failed password checks.", failureReason: "Auth.LockedOut", actorUserId: user.Id, ct: ct);
        return true;
    }
}
