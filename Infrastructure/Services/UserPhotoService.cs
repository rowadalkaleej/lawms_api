using System.Security.Cryptography;
using Application.DTOs.Auths;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Persistence;

namespace Infrastructure.Services;

/// <summary>
/// Profile pictures (feature 02 revision 1, 09-revision §3). Files on disk through <see cref="IPhotoFileStore"/>;
/// the <c>user_photos</c> row holds the version, size and hash. One picture per user (R4).
/// </summary>
internal sealed class UserPhotoService(
    ApplicationDbContext db,
    IImageProcessor images,
    IPhotoFileStore files,
    IAuditService audit,
    ILogger<UserPhotoService> logger) : IUserPhotoService
{
    /// <summary>Largest upload accepted (V2). The endpoint also enforces it on the request body (P2).</summary>
    public const int MaxUploadBytes = 10 * 1024 * 1024;
    private const string UserEntity = "User";

    public async Task<Result<PhotoVersionResponse>> SetAsync(Guid userId, Stream content, long length, PhotoCrop? crop, CancellationToken ct = default)
    {
        if (length <= 0)
            return PhotoErrors.Empty;
        if (length > MaxUploadBytes)
            return PhotoErrors.TooLarge;

        var bytes = await ReadLimitedAsync(content, ct);
        if (bytes is null)
            return PhotoErrors.TooLarge;

        if (!await db.Users.AnyAsync(u => u.Id == userId, ct))
            return UserErrors.NotFound;

        var processed = images.Process(bytes, crop);
        if (processed.IsFailure)
            return processed.Error;

        var master = processed.Value.Master;
        var sha = Convert.ToHexStringLower(SHA256.HashData(master.Content));
        var photo = await db.UserPhotos.FirstOrDefaultAsync(p => p.UserId == userId, ct);
        var oldSha = photo?.Sha256;
        if (photo is null)
        {
            photo = UserPhoto.Create(userId, "image/webp", master.Content.Length, master.Size, master.Size, sha);
            db.UserPhotos.Add(photo);
        }
        else
        {
            photo.Replace("image/webp", master.Content.Length, master.Size, master.Size, sha);
        }

        // Files first, then the row: readers follow the row's version, so they never see a missing file.
        await files.WriteAsync(userId, photo.Version, processed.Value.Renditions, ct);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            files.DeleteAllExcept(userId, oldSha is null ? null : await CurrentVersionAsync(userId));
            throw;
        }
        files.DeleteAllExcept(userId, photo.Version);

        await audit.LogAsync(AuditAction.ProfilePhotoChanged, AuditOutcome.Success, UserEntity, userId.ToString(),
            "Profile picture changed.", oldValues: oldSha is null ? null : new { Sha256 = oldSha },
            newValues: new { Sha256 = sha, photo.SizeBytes, Size = master.Size }, ct: ct);
        return new PhotoVersionResponse(photo.Version);
    }

    public async Task<Result> RemoveAsync(Guid userId, CancellationToken ct = default)
    {
        var photo = await db.UserPhotos.FirstOrDefaultAsync(p => p.UserId == userId, ct);
        if (photo is null)
            return Result.Success();   // idempotent (05-api)

        db.UserPhotos.Remove(photo);
        await db.SaveChangesAsync(ct);
        files.DeleteAllExcept(userId, null);   // a file left behind is removed by the daily clean-up
        await audit.LogAsync(AuditAction.ProfilePhotoRemoved, AuditOutcome.Success, UserEntity, userId.ToString(),
            "Profile picture removed.", oldValues: new { photo.Sha256 }, ct: ct);
        return Result.Success();
    }

    public async Task<Result<UserPhotoContent>> GetAsync(Guid userId, int? size, CancellationToken ct = default)
    {
        var version = await (
                from p in db.UserPhotos
                join u in db.Users on p.UserId equals u.Id
                where p.UserId == userId && u.IsActive && p.LegacyContent == null
                select p.Version)
            .AsNoTracking()
            .FirstOrDefaultAsync(ct);
        if (version is null)
            return PhotoErrors.NotFound;

        var sizeName = SizeName(size);
        var stream = files.OpenRead(userId, version, sizeName);
        if (stream is null)
        {
            logger.LogError("Photo file {Size} of user {UserId} version {Version} is missing on disk", sizeName, userId, version);
            return PhotoErrors.NotFound;
        }
        return new UserPhotoContent(stream, "image/webp", $"{version}-{sizeName}");
    }

    /// <summary>Smallest stored size that is at least the asked size; default 320.</summary>
    internal static string SizeName(int? size) => size switch
    {
        null => "320",
        <= 96 => "96",
        <= 320 => "320",
        _ => "master",
    };

    private Task<string?> CurrentVersionAsync(Guid userId) =>
        db.UserPhotos.AsNoTracking().Where(p => p.UserId == userId).Select(p => p.Version).FirstOrDefaultAsync();

    /// <summary>Reads at most <see cref="MaxUploadBytes"/>; null when the stream is longer than declared (P2).</summary>
    private static async Task<byte[]?> ReadLimitedAsync(Stream content, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await content.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > MaxUploadBytes)
                return null;
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }
}
