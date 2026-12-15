using Application.DTOs.Auths;

namespace Application.Interfaces;

/// <summary>Profile pictures (feature 02). Upload and remove act on the caller only (rule P1).</summary>
public interface IUserPhotoService
{
    Task<Result<PhotoVersionResponse>> SetAsync(Guid userId, Stream content, long length, PhotoCrop? crop, CancellationToken ct = default);

    Task<Result> RemoveAsync(Guid userId, CancellationToken ct = default);

    /// <summary>
    /// The picture of an active user in the smallest stored size at least <paramref name="size"/> pixels
    /// (96, 320 or the master; default 320), or <c>Photo.NotFound</c> (rule P9).
    /// </summary>
    Task<Result<UserPhotoContent>> GetAsync(Guid userId, int? size, CancellationToken ct = default);
}
