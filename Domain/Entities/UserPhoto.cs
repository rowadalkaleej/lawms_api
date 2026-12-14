namespace Domain.Entities;

/// <summary>
/// A user's profile picture (feature 02, 04-schema). One row per user, keyed by the user id. Holds only
/// the server re-encoded WebP (never the original upload, rule P5).
/// </summary>
public sealed class UserPhoto
{
    public const int MaxStoredBytes = 2 * 1024 * 1024;

    public Guid UserId { get; private set; }
    public byte[] Content { get; private set; } = [];
    public string ContentType { get; private set; } = "image/webp";
    public int SizeBytes { get; private set; }
    public short Width { get; private set; }
    public short Height { get; private set; }
    public string Sha256 { get; private set; } = string.Empty;
    public string Version { get; private set; } = string.Empty;
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    private UserPhoto() { }

    public static UserPhoto Create(Guid userId, byte[] content, string contentType, int width, int height, string sha256)
    {
        var now = DateTime.UtcNow;
        var photo = new UserPhoto { UserId = userId, CreatedAtUtc = now };
        photo.Set(content, contentType, width, height, sha256, now);
        return photo;
    }

    public void Replace(byte[] content, string contentType, int width, int height, string sha256) =>
        Set(content, contentType, width, height, sha256, DateTime.UtcNow);

    private void Set(byte[] content, string contentType, int width, int height, string sha256, DateTime now)
    {
        if (content.Length is 0 or > MaxStoredBytes)
            throw new ArgumentOutOfRangeException(nameof(content), "Photo content size is out of range.");
        Content = content;
        ContentType = contentType;
        SizeBytes = content.Length;
        Width = (short)width;
        Height = (short)height;
        Sha256 = sha256;
        Version = NewVersion();
        UpdatedAtUtc = now;
    }

    /// <summary>Changes on every upload; goes into image URLs and the ETag, so caches never show an old picture.</summary>
    private static string NewVersion() => Guid.CreateVersion7().ToString("N")[..16] + Guid.NewGuid().ToString("N")[..8];
}
