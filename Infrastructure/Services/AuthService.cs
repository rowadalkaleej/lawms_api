using System.Text.Encodings.Web;
using Application.Abstractions.Authentication;
using Application.Abstractions.Email;
using Application.Abstractions.Notifications;
using Application.DTOs.Auths;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Authentication;
using Infrastructure.Email;
using Infrastructure.Persistence;

namespace Infrastructure.Services;

/// <summary>
/// Sign-in, refresh rotation with reuse detection, sessions and password flows
/// (03-design §3.1–§3.6). Raw refresh tokens exist only in memory and in the returned
/// <see cref="AuthResult"/>; the database holds HMACs.
/// </summary>
internal sealed class AuthService(
    ApplicationDbContext db,
    UserManager<ApplicationUser> userManager,
    IJwtProvider jwtProvider,
    IRefreshTokenHasher hasher,
    IOptions<RefreshTokenOptions> refreshOptions,
    IUserProfileService profiles,
    IUserSecurityService security,
    IPermissionStampCache stampCache,
    IAuditService audit,
    IClientContext client,
    IEmailSender emailSender,
    IOptions<FrontendOptions> frontend,
    IAttemptThrottle throttle,
    INotificationPublisher notifications,
    TimeProvider time,
    ILogger<AuthService> logger) : IAuthService
{
    private const string UserEntity = "User";

    // Constant work on the unknown-email path (R21): verify against a real hash of a random value.
    private static readonly string DummyHash =
        new PasswordHasher<ApplicationUser>().HashPassword(null!, Guid.NewGuid().ToString("N"));

    private readonly RefreshTokenOptions _refresh = refreshOptions.Value;

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    // ───────────────────────────── login ─────────────────────────────

    public async Task<Result<AuthResult>> LoginAsync(string email, string password, CancellationToken ct = default)
    {
        if (throttle.TryAcquire("login", email, 5, TimeSpan.FromMinutes(1)) is { } wait)
            return TooMany(wait);

        var user = await userManager.FindByEmailAsync(email.Trim());
        if (user is null)
        {
            userManager.PasswordHasher.VerifyHashedPassword(null!, DummyHash, password);
            await audit.LogAsync(AuditAction.LoginFailed, AuditOutcome.Failure, UserEntity, null,
                "Sign-in with an unknown email.", failureReason: AuthErrors.InvalidCredentials.Code, ct: ct);
            return AuthErrors.InvalidCredentials;
        }

        if (await userManager.IsLockedOutAsync(user))
        {
            await audit.LogAsync(AuditAction.LoginFailed, AuditOutcome.Failure, UserEntity, user.Id.ToString(),
                "Sign-in while locked out.", failureReason: "Auth.LockedOut", actorUserId: user.Id, ct: ct);
            return AuthErrors.LockedOut(user.LockoutEnd);
        }

        if (!await userManager.CheckPasswordAsync(user, password))
        {
            await userManager.AccessFailedAsync(user);
            if (await userManager.IsLockedOutAsync(user))
            {
                // Lockout revokes every session (R12, R20).
                await security.RevokeAllSessionsAsync(user.Id, SessionRevokeReason.LockedOut, ct: ct);
                var minutes = (int)Math.Ceiling(userManager.Options.Lockout.DefaultLockoutTimeSpan.TotalMinutes);
                Notify(NotificationTypes.AccountLocked, user.Id,
                    new() { ["minutes"] = minutes.ToString(System.Globalization.CultureInfo.InvariantCulture) });
                await audit.LogAsync(AuditAction.LockedOut, AuditOutcome.Failure, UserEntity, user.Id.ToString(),
                    "Account locked after repeated failed sign-ins.", failureReason: "Auth.LockedOut",
                    actorUserId: user.Id, ct: ct);
            }
            else
            {
                await audit.LogAsync(AuditAction.LoginFailed, AuditOutcome.Failure, UserEntity, user.Id.ToString(),
                    "Wrong password.", failureReason: AuthErrors.InvalidCredentials.Code, actorUserId: user.Id, ct: ct);
            }
            return AuthErrors.InvalidCredentials;
        }

        // Status is revealed only after a correct password, so it cannot be used to probe accounts (R21).
        if (!user.IsActive)
        {
            await audit.LogAsync(AuditAction.LoginFailed, AuditOutcome.Failure, UserEntity, user.Id.ToString(),
                "Sign-in to a deactivated account.", failureReason: AuthErrors.UserInactive.Code, actorUserId: user.Id, ct: ct);
            return AuthErrors.UserInactive;
        }

        await userManager.ResetAccessFailedCountAsync(user);

        // "New sign-in" (feature 04): a browser not seen in any earlier session; never on the first sign-in ever.
        var userAgent = client.UserAgent is { Length: > 500 } ua ? ua[..500] : client.UserAgent;
        var newBrowser = await db.UserSessions.AnyAsync(s => s.UserId == user.Id, ct)
            && !await db.UserSessions.AnyAsync(s => s.UserId == user.Id && s.UserAgent == userAgent, ct);

        var now = Now;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var evicted = await EnforceSessionLimitAsync(user.Id, now, ct);
        var session = UserSession.Start(user.Id, _refresh.AbsoluteLifetime, client.IpAddress, client.UserAgent, now);
        var raw = hasher.Generate();
        var token = RefreshToken.Issue(session, hasher.Hash(raw), _refresh.IdleLifetime, client.IpAddress, now);
        db.UserSessions.Add(session);
        db.RefreshTokens.Add(token);
        user.RecordLogin();
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        foreach (var id in evicted)
            await audit.LogAsync(AuditAction.SessionLimitRevoked, AuditOutcome.Success, UserEntity, user.Id.ToString(),
                $"Oldest session {id} ended: limit of {_refresh.MaxSessionsPerUser} sessions reached.", actorUserId: user.Id, ct: ct);
        if (newBrowser)
            Notify(NotificationTypes.NewSignIn, user.Id,
                new() { ["device"] = DescribeBrowser(userAgent), ["ip"] = client.IpAddress ?? "-" },
                $"signin:{DescribeBrowser(userAgent)}");
        await audit.LogAsync(AuditAction.LoginSucceeded, AuditOutcome.Success, UserEntity, user.Id.ToString(),
            "Signed in.", actorUserId: user.Id, ct: ct);

        return await IssueAsync(user, session, raw, token, ct);
    }

    // ───────────────────────────── refresh ─────────────────────────────

    public async Task<Result<AuthResult>> RefreshAsync(string rawRefreshToken, CancellationToken ct = default)
    {
        var hash = hasher.Hash(rawRefreshToken);
        var now = Now;

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        // Row lock: a concurrent refresh with the same token waits here, then sees it revoked (reuse).
        var token = (await db.RefreshTokens
            .FromSql($"SELECT * FROM lawms.refresh_tokens WHERE token_hash = {hash} FOR UPDATE")
            .ToListAsync(ct)).FirstOrDefault();
        if (token is null)
            return AuthErrors.InvalidRefreshToken;

        var session = await db.UserSessions.FirstAsync(s => s.Id == token.SessionId, ct);

        if (token.IsRevoked)
        {
            // Superseded = issued by a refresh whose answer was lost and replaced by a grace refresh: never valid again.
            if (token.RevokeReason is not (SessionRevokeReason.Rotated or SessionRevokeReason.Superseded))
                return AuthErrors.InvalidRefreshToken;

            if (await TryGraceAsync(token, session, now, ct) is { } grace)
            {
                await tx.CommitAsync(ct);
                if (grace.User is null || grace.Next is null)
                    return AuthErrors.UserInactiveSession;
                await audit.LogAsync(AuditAction.TokenRefreshedGrace, AuditOutcome.Success, UserEntity, grace.User.Id.ToString(),
                    $"Session {session.Id} refreshed with token {token.Id} again {(now - token.RevokedAtUtc!.Value).TotalSeconds:0.#} s after rotation; undelivered token {grace.Superseded} replaced by {grace.Next.Id}.",
                    actorUserId: grace.User.Id, ct: ct);
                return await IssueAsync(grace.User, session, grace.Raw, grace.Next, ct);
            }

            // Reuse of a rotated token: assume theft. Revoke everything, kill live access tokens (R10, R12).
            await security.RevokeAllSessionsAsync(session.UserId, SessionRevokeReason.Reused, ct: ct);
            await security.InvalidateTokensAsync(session.UserId, ct);
            await tx.CommitAsync(ct);
            Notify(NotificationTypes.SuspiciousSession, session.UserId);
            await audit.LogAsync(AuditAction.RefreshTokenReused, AuditOutcome.Failure, UserEntity, session.UserId.ToString(),
                $"A rotated refresh token of session {session.Id} was presented again; all sessions revoked.",
                failureReason: AuthErrors.RefreshTokenReused.Code, actorUserId: session.UserId, ct: ct);
            return AuthErrors.RefreshTokenReused;
        }

        if (session.IsRevoked)
            return AuthErrors.InvalidRefreshToken;

        if (token.IsExpired(now) || session.IsAbsoluteExpired(now))
        {
            token.Revoke(SessionRevokeReason.Expired, now);
            session.Revoke(SessionRevokeReason.Expired, now);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return AuthErrors.SessionExpired;
        }

        var user = await userManager.FindByIdAsync(session.UserId.ToString());
        if (user is null || !user.IsActive || await userManager.IsLockedOutAsync(user))
        {
            var reason = user is { IsActive: true } ? SessionRevokeReason.LockedOut : SessionRevokeReason.Deactivated;
            await security.RevokeAllSessionsAsync(session.UserId, reason, ct: ct);
            await tx.CommitAsync(ct);
            return AuthErrors.UserInactiveSession;
        }

        // Rotate in steps so the "one active token per session" index holds at every statement.
        token.Rotate(now);
        await db.SaveChangesAsync(ct);
        var raw = hasher.Generate();
        var next = RefreshToken.Issue(session, hasher.Hash(raw), _refresh.IdleLifetime, client.IpAddress, now);
        db.RefreshTokens.Add(next);
        session.Touch(client.IpAddress, now);
        await db.SaveChangesAsync(ct);
        token.LinkReplacement(next.Id);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        await audit.LogAsync(AuditAction.TokenRefreshed, AuditOutcome.Success, UserEntity, user.Id.ToString(),
            $"Session {session.Id} refreshed.", actorUserId: user.Id, ct: ct);

        return await IssueAsync(user, session, raw, next, ct);
    }

    private sealed record GraceRefresh(ApplicationUser? User, string Raw, RefreshToken? Next, Guid Superseded)
    {
        public static readonly GraceRefresh Inactive = new(null, string.Empty, null, Guid.Empty);
    }

    /// <summary>
    /// R10a (09-revision-refresh-grace): the answer of a refresh was lost (reload), so the browser sends the token it
    /// had again. Within the grace window, in the same session and browser, while the successor was never used, the
    /// successor is retired and a new token issued. Returns null when any condition fails: the caller treats it as reuse.
    /// </summary>
    private async Task<GraceRefresh?> TryGraceAsync(RefreshToken token, UserSession session, DateTime now, CancellationToken ct)
    {
        if (!token.CanUseGrace(now, _refresh.GraceWindow))                                     // C1, C2, C5
            return null;
        if (session.IsRevoked || session.IsAbsoluteExpired(now))                                // C3
            return null;
        var userAgent = client.UserAgent is { Length: > 500 } ua ? ua[..500] : client.UserAgent;
        if (string.IsNullOrEmpty(userAgent) || !string.Equals(session.UserAgent, userAgent, StringComparison.Ordinal))
            return null;                                                                        // C6

        var successorId = token.ReplacedById!.Value;
        var successor = (await db.RefreshTokens
            .FromSql($"SELECT * FROM lawms.refresh_tokens WHERE id = {successorId} FOR UPDATE")
            .ToListAsync(ct)).FirstOrDefault();
        if (successor is null || successor.IsRevoked || successor.UsedAtUtc is not null || successor.SessionId != session.Id)
            return null;                                                                        // C4

        var user = await userManager.FindByIdAsync(session.UserId.ToString());
        if (user is null || !user.IsActive || await userManager.IsLockedOutAsync(user))         // C7
        {
            var reason = user is { IsActive: true } ? SessionRevokeReason.LockedOut : SessionRevokeReason.Deactivated;
            await security.RevokeAllSessionsAsync(session.UserId, reason, ct: ct);
            return GraceRefresh.Inactive;
        }

        successor.Revoke(SessionRevokeReason.Superseded, now);
        await db.SaveChangesAsync(ct);
        var raw = hasher.Generate();
        var next = RefreshToken.Issue(session, hasher.Hash(raw), _refresh.IdleLifetime, client.IpAddress, now);
        db.RefreshTokens.Add(next);
        session.Touch(client.IpAddress, now);
        await db.SaveChangesAsync(ct);
        token.UseGrace(next.Id, now);
        await db.SaveChangesAsync(ct);
        return new GraceRefresh(user, raw, next, successor.Id);
    }

    // ───────────────────────────── logout & sessions ─────────────────────────────

    public async Task<Result> LogoutAsync(Guid userId, Guid? sessionId, CancellationToken ct = default)
    {
        if (sessionId is { } id)
        {
            var session = await db.UserSessions.FirstOrDefaultAsync(s => s.Id == id && s.UserId == userId, ct);
            if (session is not null)
                await RevokeSessionAsync(session, SessionRevokeReason.Logout, ct);
        }

        await audit.LogAsync(AuditAction.Logout, AuditOutcome.Success, UserEntity, userId.ToString(),
            $"Signed out of session {sessionId}.", ct: ct);
        return Result.Success();
    }

    public async Task<Result> LogoutEverywhereAsync(Guid userId, CancellationToken ct = default)
    {
        await security.RevokeAllSessionsAsync(userId, SessionRevokeReason.LogoutEverywhere, ct: ct);
        await security.InvalidateTokensAsync(userId, ct);
        await audit.LogAsync(AuditAction.LogoutEverywhere, AuditOutcome.Success, UserEntity, userId.ToString(),
            "Signed out of every session.", ct: ct);
        return Result.Success();
    }

    public async Task<Result<IReadOnlyList<SessionItem>>> GetSessionsAsync(
        Guid userId, Guid? currentSessionId, CancellationToken ct = default)
    {
        var now = Now;
        var sessions = await db.UserSessions.AsNoTracking()
            .Where(s => s.UserId == userId && s.RevokedAtUtc == null && s.AbsoluteExpiresAtUtc > now)
            .OrderByDescending(s => s.LastUsedAtUtc)
            .Select(s => new SessionItem(
                s.Id, s.CreatedAtUtc, s.LastUsedAtUtc, s.AbsoluteExpiresAtUtc, s.LastIp, s.UserAgent,
                s.Id == currentSessionId))
            .ToListAsync(ct);
        return sessions;
    }

    public async Task<Result> RevokeSessionAsync(Guid userId, Guid sessionId, CancellationToken ct = default)
    {
        var session = await db.UserSessions.FirstOrDefaultAsync(
            s => s.Id == sessionId && s.UserId == userId && s.RevokedAtUtc == null, ct);
        if (session is null)
            return AuthErrors.SessionNotFound;

        await RevokeSessionAsync(session, SessionRevokeReason.UserRevoked, ct);
        await audit.LogAsync(AuditAction.SessionRevoked, AuditOutcome.Success, UserEntity, userId.ToString(),
            $"Session {sessionId} revoked by its owner.", ct: ct);
        return Result.Success();
    }

    // ───────────────────────────── passwords ─────────────────────────────

    public async Task<Result<AuthResult>> ChangePasswordAsync(
        Guid userId, Guid? sessionId, string currentPassword, string newPassword, CancellationToken ct = default)
    {
        var user = await userManager.FindByIdAsync(userId.ToString());
        if (user is null || !user.IsActive)
            return AuthErrors.UserInactive;

        var now = Now;
        var session = sessionId is { } sid
            ? await db.UserSessions.FirstOrDefaultAsync(s => s.Id == sid && s.UserId == userId, ct)
            : null;
        if (session is null || session.IsRevoked || session.IsAbsoluteExpired(now))
            return AuthErrors.SessionExpired;

        if (!await userManager.CheckPasswordAsync(user, currentPassword))
        {
            await audit.LogAsync(AuditAction.PasswordChanged, AuditOutcome.Failure, UserEntity, userId.ToString(),
                "Password change with a wrong current password.", failureReason: AuthErrors.WrongCurrentPassword.Code, ct: ct);
            return AuthErrors.WrongCurrentPassword;
        }

        var changed = await userManager.ChangePasswordAsync(user, currentPassword, newPassword);
        if (!changed.Succeeded)
            return AuthErrors.PasswordRejected(changed.Errors.Select(e => e.Description));

        user.PasswordChanged();
        await userManager.UpdateAsync(user);
        stampCache.Evict(userId);

        // Every other session ends (R12); this one keeps its refresh cookie.
        await security.RevokeAllSessionsAsync(userId, SessionRevokeReason.PasswordChanged, session.Id, ct);
        Notify(NotificationTypes.PasswordChanged, userId);
        await audit.LogAsync(AuditAction.PasswordChanged, AuditOutcome.Success, UserEntity, userId.ToString(),
            "Password changed; other sessions revoked.", ct: ct);

        return await IssueAsync(user, session, null, null, ct);
    }

    public async Task<Result> ForgotPasswordAsync(string email, CancellationToken ct = default)
    {
        if (throttle.TryAcquire("forgot", email, 3, TimeSpan.FromMinutes(15)) is { } wait)
            return TooMany(wait);

        var user = await userManager.FindByEmailAsync(email.Trim());
        if (user is null || !user.IsActive)
            return Result.Success();    // same answer for every email (R21)

        var token = await userManager.GeneratePasswordResetTokenAsync(user);
        var link = $"{frontend.Value.ResetPasswordUrl}?email={Uri.EscapeDataString(user.Email!)}&token={Uri.EscapeDataString(token)}";
        var safeLink = HtmlEncoder.Default.Encode(link);
        var body = user.PreferredLanguage == Languages.Arabic
            ? $"<p dir=\"rtl\">لإعادة تعيين كلمة المرور، افتح الرابط التالي خلال ساعتين:</p><p><a href=\"{safeLink}\">إعادة تعيين كلمة المرور</a></p>"
            : $"<p>To reset your password, open this link within two hours:</p><p><a href=\"{safeLink}\">Reset password</a></p>";

        try
        {
            await emailSender.SendAsync(new EmailMessage(user.Email!, "LAWMS password reset", body), ct);
        }
        catch (Exception ex)
        {
            // The answer stays the same either way; the failure is logged without the link.
            logger.LogError(ex, "Sending the password reset email failed for user {UserId}", user.Id);
        }

        await audit.LogAsync(AuditAction.PasswordResetRequested, AuditOutcome.Success, UserEntity, user.Id.ToString(),
            "Password reset requested.", actorUserId: user.Id, ct: ct);
        return Result.Success();
    }

    public async Task<Result> ResetPasswordAsync(string email, string token, string newPassword, CancellationToken ct = default)
    {
        if (throttle.TryAcquire("reset", email, 3, TimeSpan.FromMinutes(15)) is { } wait)
            return TooMany(wait);

        var user = await userManager.FindByEmailAsync(email.Trim());
        if (user is null || !user.IsActive)
            return AuthErrors.InvalidResetToken;

        var reset = await userManager.ResetPasswordAsync(user, token, newPassword);
        if (!reset.Succeeded)
        {
            if (reset.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.InvalidToken)))
            {
                await audit.LogAsync(AuditAction.PasswordReset, AuditOutcome.Failure, UserEntity, user.Id.ToString(),
                    "Password reset with an invalid or expired token.", failureReason: AuthErrors.InvalidResetToken.Code,
                    actorUserId: user.Id, ct: ct);
                return AuthErrors.InvalidResetToken;
            }
            return AuthErrors.PasswordRejected(reset.Errors.Select(e => e.Description));
        }

        user.PasswordChanged();
        await userManager.UpdateAsync(user);
        await userManager.SetLockoutEndDateAsync(user, null);
        await userManager.ResetAccessFailedCountAsync(user);
        stampCache.Evict(user.Id);
        await security.RevokeAllSessionsAsync(user.Id, SessionRevokeReason.PasswordReset, ct: ct);
        Notify(NotificationTypes.PasswordChanged, user.Id);

        await audit.LogAsync(AuditAction.PasswordReset, AuditOutcome.Success, UserEntity, user.Id.ToString(),
            "Password reset; all sessions revoked.", actorUserId: user.Id, ct: ct);
        return Result.Success();
    }

    // ───────────────────────────── helpers ─────────────────────────────

    /// <summary>Adds a personal notification to this unit of work; the following audit save commits it.</summary>
    private void Notify(string type, Guid userId, Dictionary<string, string>? parameters = null, string? dedupe = null) =>
        notifications.Publish(new NotificationRequest(type, RecipientSpec.User(userId), userId,
            new NotificationSubject("user", userId.ToString()), parameters, dedupe is null ? null : $"{type}:{dedupe}"));

    /// <summary>A short, human browser name from a user agent (no full string in notifications).</summary>
    internal static string DescribeBrowser(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent))
            return "Unknown browser";
        var browser = userAgent switch
        {
            var u when u.Contains("Edg/", StringComparison.Ordinal) => "Edge",
            var u when u.Contains("OPR/", StringComparison.Ordinal) => "Opera",
            var u when u.Contains("Firefox/", StringComparison.Ordinal) => "Firefox",
            var u when u.Contains("Chrome/", StringComparison.Ordinal) => "Chrome",
            var u when u.Contains("Safari/", StringComparison.Ordinal) => "Safari",
            _ => "Browser",
        };
        var os = userAgent switch
        {
            var u when u.Contains("Windows", StringComparison.Ordinal) => "Windows",
            var u when u.Contains("Android", StringComparison.Ordinal) => "Android",
            var u when u.Contains("iPhone", StringComparison.Ordinal) || u.Contains("iPad", StringComparison.Ordinal) => "iOS",
            var u when u.Contains("Mac OS", StringComparison.Ordinal) => "macOS",
            var u when u.Contains("Linux", StringComparison.Ordinal) => "Linux",
            _ => null,
        };
        return os is null ? browser : $"{browser} on {os}";
    }

    private async Task<AuthResult> IssueAsync(
        ApplicationUser user, UserSession session, string? rawRefresh, RefreshToken? token, CancellationToken ct)
    {
        var me = await profiles.GetMeAsync(user.Id, ct)
            ?? throw new InvalidOperationException("The signed-in user no longer exists.");
        var access = jwtProvider.Create(user, [.. me.Roles.Select(r => r.Name)], me.Permissions, session.Id);
        return new AuthResult(access.Value, access.ExpiresAtUtc, rawRefresh, token?.ExpiresAtUtc, session.AbsoluteExpiresAtUtc, me);
    }

    /// <summary>Keeps at most <c>MaxSessionsPerUser − 1</c> live sessions before a new sign-in (R11).</summary>
    private async Task<List<Guid>> EnforceSessionLimitAsync(Guid userId, DateTime now, CancellationToken ct)
    {
        var live = await db.UserSessions
            .Where(s => s.UserId == userId && s.RevokedAtUtc == null && s.AbsoluteExpiresAtUtc > now)
            .OrderBy(s => s.LastUsedAtUtc)
            .ToListAsync(ct);

        var excess = live.Count - (_refresh.MaxSessionsPerUser - 1);
        var evicted = new List<Guid>();
        foreach (var session in live.Take(Math.Max(excess, 0)))
        {
            await RevokeSessionAsync(session, SessionRevokeReason.SessionLimit, ct, save: false);
            evicted.Add(session.Id);
        }
        return evicted;
    }

    private async Task RevokeSessionAsync(UserSession session, SessionRevokeReason reason, CancellationToken ct, bool save = true)
    {
        var now = Now;
        session.Revoke(reason, now);
        var tokens = await db.RefreshTokens.Where(t => t.SessionId == session.Id && t.RevokedAtUtc == null).ToListAsync(ct);
        foreach (var t in tokens)
            t.Revoke(reason, now);
        if (save)
            await db.SaveChangesAsync(ct);
    }

    private static Error TooMany(TimeSpan wait) => AuthErrors.TooManyAttempts with
    {
        Metadata = new Dictionary<string, object?> { ["retryAfter"] = (int)Math.Ceiling(wait.TotalSeconds) },
    };
}
