using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Application.Abstractions.Files;

namespace Infrastructure.Files;

/// <summary>
/// Where attachment files are kept (09 §5). Separate from the photos folder, outside the web root. Development falls
/// back to <c>App_Data/attachments</c> under the API folder.
/// </summary>
public sealed class AttachmentStorageOptions
{
    public const string SectionName = "Storage";

    [Required(ErrorMessage = "Storage:AttachmentsPath must be set to a folder the API can write to.")]
    public string AttachmentsPath { get; set; } = string.Empty;

    /// <summary>F6: refuse an upload when free space after it would be below this many GB…</summary>
    [Range(0, 10_000)]
    public int AttachmentsMinFreeGb { get; set; } = 10;

    /// <summary>…or below this percentage of the volume.</summary>
    [Range(0, 90)]
    public int AttachmentsMinFreePercent { get; set; } = 10;
}

/// <summary>
/// Files on a local or mounted folder: <c>{root}/{yyyy}/{MM}/{id:N}.bin</c>, quarantine in <c>{root}/_incoming</c>.
/// Only server values in paths, no extension (nothing opens or runs them), read-only files (0440 on Linux).
/// </summary>
internal sealed partial class LocalAttachmentFileStore(IOptions<AttachmentStorageOptions> options, ILogger<LocalAttachmentFileStore> logger)
    : IAttachmentFileStore
{
    private const string Incoming = "_incoming";
    private readonly string _root = Path.GetFullPath(options.Value.AttachmentsPath);

    public string Root => _root;

    private string IncomingFolder => Path.Combine(_root, Incoming);

    [GeneratedRegex(@"^\d{4}/\d{2}/[0-9a-f]{32}\.bin$")]
    private static partial Regex KeyPattern();

    public void EnsureWritable()
    {
        CreateFolder(_root);
        CreateFolder(IncomingFolder);
        var probe = Path.Combine(IncomingFolder, $".probe-{Guid.NewGuid():N}");
        File.WriteAllText(probe, "ok");
        File.Delete(probe);
    }

    public async Task<TempFile?> SaveTempAsync(Stream content, long maxBytes, CancellationToken ct = default)
    {
        CreateFolder(IncomingFolder);
        var path = Path.Combine(IncomingFolder, $"{Guid.NewGuid():N}.part");
        var fileOptions = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Options = FileOptions.Asynchronous };
        if (!OperatingSystem.IsWindows())
            fileOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long size = 0;
        var buffer = new byte[81920];
        try
        {
            await using (var file = new FileStream(path, fileOptions))
            {
                int read;
                while ((read = await content.ReadAsync(buffer, ct)) > 0)
                {
                    size += read;
                    if (size > maxBytes)
                    {
                        await file.DisposeAsync();
                        DeleteTemp(path);
                        return null;   // F3: stop at the limit, whatever the headers said
                    }
                    sha.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), ct);
                }
                await file.FlushAsync(ct);
            }
            return new TempFile(path, size, Convert.ToHexStringLower(sha.GetHashAndReset()));
        }
        catch
        {
            DeleteTemp(path);
            throw;
        }
    }

    public string Commit(string tempPath, Guid id, DateTime nowUtc)
    {
        CheckTemp(tempPath);
        var key = $"{nowUtc.ToString("yyyy", CultureInfo.InvariantCulture)}/{nowUtc.ToString("MM", CultureInfo.InvariantCulture)}/{id:N}.bin";
        var target = FullPath(key);
        CreateFolder(Path.GetDirectoryName(target)!);
        File.Move(tempPath, target, overwrite: false);   // same volume: atomic rename
        MakeReadOnly(target);
        return key;
    }

    public string? PathOf(string storageKey)
    {
        var path = FullPath(storageKey);
        return File.Exists(path) ? path : null;
    }

    public void Delete(string storageKey)
    {
        var path = FullPath(storageKey);
        if (!File.Exists(path))
            return;
        File.SetAttributes(path, FileAttributes.Normal);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Delete(path);
    }

    public void DeleteTemp(string tempPath)
    {
        try
        {
            CheckTemp(tempPath);
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
        catch (IOException e)
        {
            logger.LogWarning(e, "Could not delete quarantine file {Path}", tempPath);
        }
    }

    public bool HasRoomFor(long bytes)
    {
        var drive = new DriveInfo(_root);
        var freeAfter = drive.AvailableFreeSpace - bytes;
        var minBytes = (long)options.Value.AttachmentsMinFreeGb * 1024 * 1024 * 1024;
        var minPercent = drive.TotalSize * options.Value.AttachmentsMinFreePercent / 100;
        return freeAfter >= minBytes && freeAfter >= minPercent;
    }

    public async Task<string?> HashAsync(string storageKey, CancellationToken ct = default)
    {
        var path = PathOf(storageKey);
        if (path is null)
            return null;
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct));
    }

    public IReadOnlyList<string> StoredKeysOlderThan(TimeSpan age)
    {
        if (!Directory.Exists(_root))
            return [];
        var before = DateTime.UtcNow - age;
        return [.. Directory.EnumerateFiles(_root, "*.bin", SearchOption.AllDirectories)
            .Where(f => File.GetLastWriteTimeUtc(f) < before)
            .Select(f => Path.GetRelativePath(_root, f).Replace('\\', '/'))
            .Where(k => KeyPattern().IsMatch(k))];
    }

    public int DeleteStaleTemp(TimeSpan age)
    {
        if (!Directory.Exists(IncomingFolder))
            return 0;
        var before = DateTime.UtcNow - age;
        var n = 0;
        foreach (var f in Directory.EnumerateFiles(IncomingFolder, "*.part").Where(f => File.GetLastWriteTimeUtc(f) < before))
        {
            DeleteTemp(f);
            n++;
        }
        return n;
    }

    public StorageUsage Usage()
    {
        var drive = new DriveInfo(_root);
        long used = 0;
        var count = 0;
        if (Directory.Exists(_root))
            foreach (var f in Directory.EnumerateFiles(_root, "*.bin", SearchOption.AllDirectories))
            {
                used += new FileInfo(f).Length;
                count++;
            }
        return new StorageUsage(used, drive.AvailableFreeSpace, drive.TotalSize, count);
    }

    private string FullPath(string storageKey)
    {
        if (!KeyPattern().IsMatch(storageKey))
            throw new ArgumentException("Invalid storage key.", nameof(storageKey));
        var path = Path.GetFullPath(Path.Combine(_root, storageKey));
        if (!path.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new ArgumentException("Invalid storage key.", nameof(storageKey));
        return path;
    }

    private void CheckTemp(string tempPath)
    {
        var full = Path.GetFullPath(tempPath);
        if (!full.StartsWith(IncomingFolder + Path.DirectorySeparatorChar, StringComparison.Ordinal) || !full.EndsWith(".part", StringComparison.Ordinal))
            throw new ArgumentException("Not a quarantine file.", nameof(tempPath));
    }

    private static void MakeReadOnly(string path)
    {
        if (OperatingSystem.IsWindows())
            File.SetAttributes(path, FileAttributes.ReadOnly);
        else
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.GroupRead);
    }

    private static void CreateFolder(string folder)
    {
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(folder);
        else
            Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}

public static class AttachmentStorageStartup
{
    /// <summary>The attachments folder must exist and be writable, or the API does not start (09 §5).</summary>
    public static void PrepareAttachmentStorage(this Microsoft.AspNetCore.Builder.WebApplication app)
    {
        var store = app.Services.GetRequiredService<LocalAttachmentFileStore>();
        try
        {
            store.EnsureWritable();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(
                $"Storage:AttachmentsPath '{store.Root}' is not a folder the API can write to. Create it and give the API write access.", e);
        }
    }
}
