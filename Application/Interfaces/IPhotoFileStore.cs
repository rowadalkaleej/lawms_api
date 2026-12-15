namespace Application.Interfaces;

/// <summary>
/// Picture files on the server's disk (feature 02 revision 1, 09-revision §3). Files are named only from the
/// user id, the version and the size name, never from user input.
/// </summary>
public interface IPhotoFileStore
{
    /// <summary>Writes every size of one version; each file appears whole (temp file, then move).</summary>
    Task WriteAsync(Guid userId, string version, IReadOnlyList<PhotoRendition> renditions, CancellationToken ct = default);

    /// <summary>Opens one size of one version, or null when the file is missing.</summary>
    Stream? OpenRead(Guid userId, string version, string sizeName);

    /// <summary>Deletes every file of the user except those of <paramref name="keepVersion"/> (null deletes all).</summary>
    void DeleteAllExcept(Guid userId, string? keepVersion);

    /// <summary>Users that have a folder on disk (for the clean-up job).</summary>
    IReadOnlyList<Guid> UsersWithFiles();

    /// <summary>Deletes temp files and files of other versions older than <paramref name="olderThan"/>; returns how many.</summary>
    int DeleteStale(Guid userId, string? keepVersion, TimeSpan olderThan);
}
