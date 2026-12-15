namespace Domain.Entities;

/// <summary>
/// A user's profile picture (feature 02, revision 1). One row per user, keyed by the user id. The picture files
/// live on the server's disk (<c>Storage:PhotosPath</c>/{userId}/{version}_{size}.webp); this row holds only the
/// facts the API needs without touching the disk: version (for URLs and caches), master size and hash.
/// </summary>
public sealed class UserPhoto
{
    /// <summary>Largest master file we expect (1080 px WebP is far below it); also a database check.</summary>
    public const int MaxStoredBytes = 2 * 1024 * 1024;

    public Guid UserId { get; private set; }

    /// <summary>
    /// Bytes stored in the database before revision 1. Only read by the one-time move to files at startup, which
    /// then clears it. The column is dropped in a later release (09-revision §3.7).
    /// </summary>
    public byte[]? LegacyContent { get; private set; }

    public string ContentType { get; private set; } = "image/webp";
    public int SizeBytes { get; private set; }
    public short Width { get; private set; }
    public short Height { get; private set; }
    public string Sha256 { get; private set; } = string.Empty;
    public string Version { get; private set; } = string.Empty;
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    private UserPhoto() { }

    public static UserPhoto Create(Guid userId, string contentType, int sizeBytes, int width, int height, string sha256)
    {
        var now = DateTime.UtcNow;
        var photo = new UserPhoto { UserId = userId, CreatedAtUtc = now };
        photo.Set(contentType, sizeBytes, width, height, sha256, now);
        return photo;
    }

    public void Replace(string contentType, int sizeBytes, int width, int height, string sha256) =>
        Set(contentType, sizeBytes, width, height, sha256, DateTime.UtcNow);

    /// <summary>The legacy bytes are now files on disk (same version, so cached URLs stay valid).</summary>
    public void MovedToFiles(int sizeBytes, int width, int height)
    {
        LegacyContent = null;
        SizeBytes = sizeBytes;
        Width = (short)width;
        Height = (short)height;
        ContentType = "image/webp";
    }

    private void Set(string contentType, int sizeBytes, int width, int height, string sha256, DateTime now)
    {
        if (sizeBytes is <= 0 or > MaxStoredBytes)
            throw new ArgumentOutOfRangeException(nameof(sizeBytes), "Photo size is out of range.");
        LegacyContent = null;
        ContentType = contentType;
        SizeBytes = sizeBytes;
        Width = (short)width;
        Height = (short)height;
        Sha256 = sha256;
        Version = NewVersion();
        UpdatedAtUtc = now;
    }

    /// <summary>Changes on every upload; goes into file names, image URLs and the ETag, so caches never show an old picture.</summary>
    private static string NewVersion() => Guid.CreateVersion7().ToString("N")[..16] + Guid.NewGuid().ToString("N")[..8];
}
