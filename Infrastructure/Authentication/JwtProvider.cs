using System.Text;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Infrastructure.Authentication;

public sealed record AccessToken(string Value, DateTime ExpiresAtUtc);

public interface IJwtProvider
{
    AccessToken Create(
        ApplicationUser user,
        IReadOnlyCollection<string> roleNames,
        IReadOnlyCollection<string> permissions,
        Guid sessionId);
}

/// <summary>HS256 access tokens with a <c>kid</c> header (03-design §3.2, rules R1–R4).</summary>
internal sealed class JwtProvider(IOptions<JwtOptions> options, TimeProvider time) : IJwtProvider
{
    private readonly JwtOptions _options = options.Value;
    private readonly JsonWebTokenHandler _handler = new() { SetDefaultTimesOnTokenCreation = false };

    public AccessToken Create(
        ApplicationUser user,
        IReadOnlyCollection<string> roleNames,
        IReadOnlyCollection<string> permissions,
        Guid sessionId)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var expires = now.AddMinutes(_options.AccessTokenMinutes);

        var claims = new Dictionary<string, object>
        {
            [JwtRegisteredClaimNames.Sub] = user.Id.ToString(),
            [JwtRegisteredClaimNames.Email] = user.Email ?? string.Empty,
            [JwtRegisteredClaimNames.Name] = user.UserName ?? string.Empty,
            [JwtRegisteredClaimNames.Jti] = Guid.NewGuid().ToString("N"),
            [CustomClaimTypes.NameEn] = user.FullNameEn,
            [CustomClaimTypes.NameAr] = user.FullNameAr,
            [CustomClaimTypes.Language] = user.PreferredLanguage,
            [CustomClaimTypes.Roles] = roleNames.ToArray(),
            [CustomClaimTypes.Permission] = permissions.ToArray(),
            [CustomClaimTypes.SecurityStamp] = user.SecurityStamp ?? string.Empty,
            [CustomClaimTypes.SessionId] = sessionId.ToString(),
            [CustomClaimTypes.PasswordChangeRequired] = user.MustChangePassword,
        };

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = _options.Issuer,
            Audience = _options.Audience,
            IssuedAt = now,
            NotBefore = now,
            Expires = expires,
            Claims = claims,
            SigningCredentials = new SigningCredentials(CurrentKey(_options), SecurityAlgorithms.HmacSha256),
        };

        return new AccessToken(_handler.CreateToken(descriptor), expires);
    }

    internal static SymmetricSecurityKey CurrentKey(JwtOptions o) =>
        new(Encoding.UTF8.GetBytes(o.Key)) { KeyId = o.KeyId };

    /// <summary>Keys accepted for validation: current and, during a rotation, the previous one (R3).</summary>
    internal static IEnumerable<SecurityKey> ValidationKeys(JwtOptions o)
    {
        yield return CurrentKey(o);
        if (!string.IsNullOrEmpty(o.PreviousKey))
            yield return new SymmetricSecurityKey(Encoding.UTF8.GetBytes(o.PreviousKey)) { KeyId = o.PreviousKeyId };
    }
}
