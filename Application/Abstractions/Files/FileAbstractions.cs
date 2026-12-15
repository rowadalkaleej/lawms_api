namespace Application.Abstractions.Files;

// Generic file pipeline (feature 05, 09 §9). Attachments use it now; the later Documents feature reuses it unchanged.

/// <summary>What the caller allows: kinds from <c>AttachmentKinds</c> and the size cap.</summary>
public sealed record FileRules(IReadOnlySet<string> AllowedKinds, long MaxBytes);

/// <summary>A file streamed to quarantine with its size and SHA-256 (computed while streaming).</summary>
public sealed record TempFile(string Path, long Size, string Sha256);

/// <summary>A file that passed every check (F7–F13), still in quarantine until committed.</summary>
public sealed record ValidatedFile(string Name, string Extension, string Kind, string ContentType, long Size, string Sha256,
    string TempPath, string ScanStatus, string? ScanEngine);

public enum ScanOutcome { Clean, Infected, Unavailable }

public sealed record ScanResult(ScanOutcome Outcome, string Engine, string? Signature = null);

/// <summary>Antivirus (F13). ClamAV <c>clamd</c> in production; a no-op scanner in Development and tests.</summary>
public interface IVirusScanner
{
    /// <summary>Scanner name, or null when scanning is turned off.</summary>
    string? Engine { get; }
    Task<ScanResult> ScanAsync(string path, CancellationToken ct = default);
}

/// <summary>Deep check of one kind (F9–F12). Returns the error code when the content is refused.</summary>
public interface IFileInspector
{
    IReadOnlyCollection<string> Kinds { get; }
    Task<Error?> InspectAsync(string path, string kind, CancellationToken ct = default);
}

public interface IFileValidationPipeline
{
    /// <summary>Streams to quarantine, then runs name, size, content, deep and antivirus checks. On failure nothing is kept.</summary>
    Task<Result<ValidatedFile>> ValidateAsync(Stream content, string fileName, FileRules rules, CancellationToken ct = default);
}

public sealed record StorageUsage(long UsedBytes, long FreeBytes, long TotalBytes, int FileCount);

/// <summary>Attachment files on the server disk (09 §5): server-made names, quarantine, atomic move, read-only files.</summary>
public interface IAttachmentFileStore
{
    /// <summary>Copies the stream to quarantine, stopping at <paramref name="maxBytes"/> (F3). Null when the file is larger.</summary>
    Task<TempFile?> SaveTempAsync(Stream content, long maxBytes, CancellationToken ct = default);

    /// <summary>Moves a validated file into place; returns the storage key (<c>yyyy/MM/{id:N}.bin</c>).</summary>
    string Commit(string tempPath, Guid id, DateTime nowUtc);

    /// <summary>Full path of a stored file for streaming (send-file, ranges), or null when missing.</summary>
    string? PathOf(string storageKey);

    void Delete(string storageKey);
    void DeleteTemp(string tempPath);

    /// <summary>True when writing <paramref name="bytes"/> keeps the free-space reserve (F6).</summary>
    bool HasRoomFor(long bytes);

    Task<string?> HashAsync(string storageKey, CancellationToken ct = default);

    /// <summary>Keys of stored files and quarantine files older than <paramref name="age"/> (orphan job).</summary>
    IReadOnlyList<string> StoredKeysOlderThan(TimeSpan age);
    int DeleteStaleTemp(TimeSpan age);
    StorageUsage Usage();
}
