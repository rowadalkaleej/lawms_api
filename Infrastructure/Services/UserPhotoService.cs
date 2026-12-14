using System.Security.Cryptography;
using Application.DTOs.Auths;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Persistence;

namespace Infrastructure.Services;

/// <summary>Profile pictures (feature 02, 03-design §1). Stored in lawms.user_photos (Q9).</summary>
internal sealed class UserPhotoService(ApplicationDbContext db, IImageProcessor images, IAuditService audit) : IUserPhotoService
{
    /// <summary>Largest upload accepted (Q7). The endpoint also enforces it on the request body (P2).</summary>
    public const int MaxUploadBytes = 2 * 1024 * 1024;
    private const string UserEntity = "User";

    public async Task<Result<PhotoVersionResponse>> SetAsync(Guid userId, Stream content, long length, CancellationToken ct = default)
    {
        if (length <= 0)
            return PhotoErrors.Empty;
        if (length > MaxUploadBytes)
            return PhotoErrors.TooLarge;

        var bytes = await ReadLimitedAsync(content, ct);
        if (bytes is null)
            return PhotoErrors.TooLarge;

        var processed = images.Normalize(bytes);
        if (processed.IsFailure)
            return processed.Error;

        if (!await db.Users.AnyAsync(u => u.Id == userId, ct))
            return UserErrors.NotFound;

        var image = processed.Value;
        var sha = Convert.ToHexStringLower(SHA256.HashData(image.Content));
        var photo = await db.UserPhotos.FirstOrDefaultAsync(p => p.UserId == userId, ct);
        var oldSha = photo?.Sha256;
        if (photo is null)
        {
            photo = UserPhoto.Create(userId, image.Content, image.ContentType, image.Width, image.Height, sha);
            db.UserPhotos.Add(photo);
        }
        else
        {
            photo.Replace(image.Content, image.ContentType, image.Width, image.Height, sha);
        }
        await db.SaveChangesAsync(ct);

        await audit.LogAsync(AuditAction.ProfilePhotoChanged, AuditOutcome.Success, UserEntity, userId.ToString(),
            "Profile picture changed.", oldValues: oldSha is null ? null : new { Sha256 = oldSha },
            newValues: new { Sha256 = sha, photo.SizeBytes }, ct: ct);
        return new PhotoVersionResponse(photo.Version);
    }

    public async Task<Result> RemoveAsync(Guid userId, CancellationToken ct = default)
    {
        var photo = await db.UserPhotos.FirstOrDefaultAsync(p => p.UserId == userId, ct);
        if (photo is null)
            return Result.Success();   // idempotent (05-api)

        db.UserPhotos.Remove(photo);
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(AuditAction.ProfilePhotoRemoved, AuditOutcome.Success, UserEntity, userId.ToString(),
            "Profile picture removed.", oldValues: new { photo.Sha256 }, ct: ct);
        return Result.Success();
    }

    public async Task<Result<UserPhotoContent>> GetAsync(Guid userId, CancellationToken ct = default)
    {
        var photo = await (
                from p in db.UserPhotos
                join u in db.Users on p.UserId equals u.Id
                where p.UserId == userId && u.IsActive
                select new UserPhotoContent(p.Content, p.ContentType, p.Version))
            .AsNoTracking()
            .FirstOrDefaultAsync(ct);
        return photo is null ? PhotoErrors.NotFound : photo;
    }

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
