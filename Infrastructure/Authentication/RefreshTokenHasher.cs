using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;

namespace Infrastructure.Authentication;

public interface IRefreshTokenHasher
{
    /// <summary>32 random bytes, base64url. Never stored or logged.</summary>
    string Generate();

    /// <summary>HMAC-SHA256(pepper, token), lowercase hex (64 chars).</summary>
    string Hash(string rawToken);
}

internal sealed class RefreshTokenHasher(IOptions<RefreshTokenOptions> options) : IRefreshTokenHasher
{
    private readonly byte[] _key = Encoding.UTF8.GetBytes(options.Value.HashKey);

    public string Generate() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    public string Hash(string rawToken) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(rawToken)));
}
