using Application.Interfaces;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace Infrastructure.Storage;

/// <summary>
/// Picture files on a local or mounted folder (09-revision §3): <c>{root}/{userId}/{version}_{size}.webp</c>.
/// Names come only from a <see cref="Guid"/>, a hex version and a fixed size name, so no path can be injected.
/// Files are written to a temp name and moved into place, so a reader never sees half a picture.
/// On Linux, folders are owner-only (0700) and files 0600.
/// </summary>
internal sealed partial class LocalPhotoFileStore(IOptions<PhotoStorageOptions> options, ILogger<LocalPhotoFileStore> logger)
    : IPhotoFileStore
{
    private const string Extension = ".webp";
    private const string TempExtension = ".tmp";
    private static readonly string[] SizeNames = ["master", "320", "96"];

    private readonly string _root = Path.GetFullPath(options.Value.PhotosPath);

    public string Root => _root;

    public async Task WriteAsync(Guid userId, string version, IReadOnlyList<PhotoRendition> renditions, CancellationToken ct = default)
    {
        CheckVersion(version);
        var folder = UserFolder(userId);
        CreateFolder(folder);
        foreach (var r in renditions)
        {
            CheckSize(r.Name);
            var target = Path.Combine(folder, FileName(version, r.Name));
            var temp = Path.Combine(folder, $"{version}_{r.Name}.{Guid.NewGuid():N}{TempExtension}");
            var fileOptions = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Options = FileOptions.Asynchronous };
            if (!OperatingSystem.IsWindows())
                fileOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using (var stream = new FileStream(temp, fileOptions))
            {
                await stream.WriteAsync(r.Content, ct);
                await stream.FlushAsync(ct);
            }
            File.Move(temp, target, overwrite: true);
        }
    }

    public Stream? OpenRead(Guid userId, string version, string sizeName)
    {
        CheckVersion(version);
        CheckSize(sizeName);
        var path = Path.Combine(UserFolder(userId), FileName(version, sizeName));
        try
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 64 * 1024, FileOptions.Asynchronous);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    public void DeleteAllExcept(Guid userId, string? keepVersion)
    {
        var folder = UserFolder(userId);
        if (!Directory.Exists(folder))
            return;
        foreach (var file in Directory.EnumerateFiles(folder))
        {
            if (keepVersion is not null && Path.GetFileName(file).StartsWith(keepVersion + "_", StringComparison.Ordinal)
                && file.EndsWith(Extension, StringComparison.Ordinal))
                continue;
            TryDelete(file);
        }
        if (keepVersion is null)
        {
            try
            {
                Directory.Delete(folder, recursive: false);
            }
            catch (IOException e)
            {
                logger.LogWarning(e, "Photo folder of user {UserId} could not be removed", userId);
            }
        }
    }

    public IReadOnlyList<Guid> UsersWithFiles()
    {
        if (!Directory.Exists(_root))
            return [];
        return Directory.EnumerateDirectories(_root)
            .Select(d => Guid.TryParseExact(Path.GetFileName(d), "D", out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty)
            .ToList();
    }

    public int DeleteStale(Guid userId, string? keepVersion, TimeSpan olderThan)
    {
        var folder = UserFolder(userId);
        if (!Directory.Exists(folder))
            return 0;
        var limit = DateTime.UtcNow - olderThan;
        var count = 0;
        foreach (var file in Directory.EnumerateFiles(folder))
        {
            var name = Path.GetFileName(file);
            var current = keepVersion is not null && name.StartsWith(keepVersion + "_", StringComparison.Ordinal)
                && name.EndsWith(Extension, StringComparison.Ordinal);
            if (current || File.GetLastWriteTimeUtc(file) > limit)
                continue;
            if (TryDelete(file))
                count++;
        }
        if (keepVersion is null && !Directory.EnumerateFileSystemEntries(folder).Any())
        {
            try { Directory.Delete(folder); }
            catch (IOException) { /* a new upload just started; next run */ }
        }
        return count;
    }

    /// <summary>Startup check (09-revision §3.1): the folder exists (created if missing) and a file can be written.</summary>
    public void EnsureWritable()
    {
        CreateFolder(_root);
        var probe = Path.Combine(_root, $".probe-{Guid.NewGuid():N}{TempExtension}");
        File.WriteAllBytes(probe, [1]);
        File.Delete(probe);
    }

    private string UserFolder(Guid userId) => Path.Combine(_root, userId.ToString("D", CultureInfo.InvariantCulture));

    private static string FileName(string version, string sizeName) => $"{version}_{sizeName}{Extension}";

    private static void CheckVersion(string version)
    {
        if (!VersionPattern().IsMatch(version))
            throw new ArgumentException("Invalid photo version.", nameof(version));
    }

    private static void CheckSize(string sizeName)
    {
        if (!SizeNames.Contains(sizeName))
            throw new ArgumentException("Invalid photo size.", nameof(sizeName));
    }

    private static void CreateFolder(string folder)
    {
        if (Directory.Exists(folder))
            return;
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(folder);
        else
            Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private bool TryDelete(string file)
    {
        try
        {
            File.Delete(file);
            return true;
        }
        catch (IOException e)
        {
            logger.LogWarning(e, "Photo file {File} could not be deleted", Path.GetFileName(file));
            return false;
        }
        catch (UnauthorizedAccessException e)
        {
            logger.LogWarning(e, "Photo file {File} could not be deleted", Path.GetFileName(file));
            return false;
        }
    }

    [GeneratedRegex("^[a-f0-9]{8,32}$")]
    private static partial Regex VersionPattern();
}
