using Application.Interfaces;
using Infrastructure.Persistence;
using Microsoft.AspNetCore.Builder;

namespace Infrastructure.Storage;

public static class PhotoStorageStartup
{
    /// <summary>
    /// Runs after migrations (09-revision §3.1, §3.7): the photos folder must be writable, or the API does not
    /// start; then pictures still stored in the database (before revision 1) are moved to files, once.
    /// </summary>
    public static async Task PreparePhotoStorageAsync(this WebApplication app)
    {
        var store = app.Services.GetRequiredService<LocalPhotoFileStore>();
        try
        {
            store.EnsureWritable();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(
                $"Storage:PhotosPath '{store.Root}' is not a folder the API can write to. Create it and give the API write access.", e);
        }

        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<LegacyPhotoMover>().MoveAsync(CancellationToken.None);
    }
}

/// <summary>Moves pictures stored in <c>user_photos.content</c> to files, keeping their version (09-revision §3.7).</summary>
internal sealed class LegacyPhotoMover(ApplicationDbContext db, IImageProcessor images, IPhotoFileStore files, ILogger<LegacyPhotoMover> logger)
{
    private const int BatchSize = 50;

    public async Task<int> MoveAsync(CancellationToken ct)
    {
        var moved = 0;
        var failed = new HashSet<Guid>();
        while (true)
        {
            var batch = await db.UserPhotos.Where(p => p.LegacyContent != null && !failed.Contains(p.UserId))
                .OrderBy(p => p.UserId).Take(BatchSize).ToListAsync(ct);
            if (batch.Count == 0)
                break;

            foreach (var photo in batch)
            {
                var result = images.Process(photo.LegacyContent!);
                if (result.IsFailure)
                {
                    logger.LogError("Stored picture of user {UserId} could not be moved to a file: {Code}", photo.UserId, result.Error.Code);
                    failed.Add(photo.UserId);
                    continue;
                }
                await files.WriteAsync(photo.UserId, photo.Version, result.Value.Renditions, ct);
                var master = result.Value.Master;
                photo.MovedToFiles(master.Content.Length, master.Size, master.Size);
                moved++;
            }
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }
        if (moved > 0)
            logger.LogInformation("Moved {Count} stored pictures to files", moved);
        return moved;
    }
}

/// <summary>Daily clean-up (09-revision §3.6): temp files, files of old versions, folders of users with no picture.</summary>
internal sealed class PhotoFileCleanup(ApplicationDbContext db, IPhotoFileStore files)
{
    public static readonly TimeSpan Grace = TimeSpan.FromHours(1);

    public async Task<int> RunAsync(CancellationToken ct)
    {
        var users = files.UsersWithFiles();
        if (users.Count == 0)
            return 0;
        var versions = await db.UserPhotos.AsNoTracking().Where(p => users.Contains(p.UserId))
            .ToDictionaryAsync(p => p.UserId, p => p.Version, ct);
        var deleted = 0;
        foreach (var user in users)
            deleted += files.DeleteStale(user, versions.GetValueOrDefault(user), Grace);
        return deleted;
    }
}
