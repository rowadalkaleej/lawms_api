using System.ComponentModel.DataAnnotations;
using System.IO.Compression;
using System.Text;
using System.Xml;
using Application.Abstractions.Files;
using Domain.Errors;
using SkiaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Exceptions;
using UglyToad.PdfPig.Tokens;

namespace Infrastructure.Files;

/// <summary>F7: file name rules. Returns the cleaned name and its single counted extension (lower case).</summary>
public static class FileNameRules
{
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private const string Forbidden = "<>:\"/\\|?*";

    public static Result<(string Name, string Extension)> Check(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return AttachmentErrors.InvalidName;
        // Strip any path the browser sent, then normalise.
        var name = raw.Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..].Normalize(NormalizationForm.FormC);
        // Drop control characters and bidi controls (U+202A–202E, U+2066–2069, U+200E/F, U+061C).
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            if (char.IsControl(ch) || ch is >= '‪' and <= '‮' || ch is >= '⁦' and <= '⁩'
                || ch is '‎' or '‏' or '؜' or '﻿')
                continue;
            sb.Append(ch);
        }
        name = sb.ToString();
        if (name.Length is < 1 or > Domain.Constants.WorkItemLimits.FileNameMax)
            return AttachmentErrors.InvalidName;
        if (name.IndexOfAny(Forbidden.ToCharArray()) >= 0 || name != name.Trim() || name.StartsWith('.') || name.EndsWith('.'))
            return AttachmentErrors.InvalidName;

        var dot = name.LastIndexOf('.');
        if (dot <= 0)
            return AttachmentErrors.InvalidName;
        var extension = name[dot..].ToLowerInvariant();
        var stem = name[..dot];
        if (stem.Trim().Length == 0 || stem != stem.TrimEnd())
            return AttachmentErrors.InvalidName;
        var baseName = stem.Split('.')[0];
        if (Reserved.Contains(baseName.Trim()))
            return AttachmentErrors.InvalidName;
        // An inner extension may not be a refused type (report.exe.pdf).
        foreach (var part in stem.Split('.').Skip(1))
            if (AttachmentKinds.Refused.Contains("." + part.Trim()))
                return AttachmentErrors.InvalidName;
        if (AttachmentKinds.Refused.Contains(extension))
            return AttachmentErrors.TypeNotAllowed;
        return (name, extension);
    }

    /// <summary>A rename keeps the stored extension (09 §8).</summary>
    public static Result<string> Rename(string? newName, string extension)
    {
        // A typed name is never a path (uploads strip the browser's path; a rename refuses it).
        if (string.IsNullOrWhiteSpace(newName) || newName.IndexOfAny(['/', '\\']) >= 0)
            return AttachmentErrors.InvalidName;
        var trimmed = newName.Trim();
        var candidate = trimmed.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? trimmed[..^extension.Length] + extension : trimmed + extension;
        var checkedName = Check(candidate);
        return checkedName.IsSuccess && checkedName.Value.Extension == extension ? checkedName.Value.Name : AttachmentErrors.InvalidName;
    }
}

/// <summary>F8: what the first bytes say the file is.</summary>
public static class FileSignature
{
    public enum Detected { Unknown, Pdf, Zip, Png, Jpeg, Refused }

    public static Detected Of(ReadOnlySpan<byte> h)
    {
        if (h.StartsWith("%PDF-"u8)) return Detected.Pdf;
        if (h.StartsWith("PK\x03\x04"u8)) return Detected.Zip;
        if (h.StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) return Detected.Png;
        if (h.StartsWith(new byte[] { 0xFF, 0xD8, 0xFF })) return Detected.Jpeg;
        // Executables, archives, legacy Office (OLE), other images and media: never allowed whatever the name says.
        if (h.StartsWith("MZ"u8) || h.StartsWith(new byte[] { 0x7F, 0x45, 0x4C, 0x46 }) || h.StartsWith(new byte[] { 0xCF, 0xFA, 0xED, 0xFE })
            || h.StartsWith(new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }) || h.StartsWith("Rar!"u8) || h.StartsWith(new byte[] { 0x37, 0x7A, 0xBC, 0xAF })
            || h.StartsWith(new byte[] { 0x1F, 0x8B }) || h.StartsWith("GIF8"u8) || h.StartsWith("{\\rtf"u8) || h.StartsWith("PK\x05\x06"u8)
            || h.StartsWith("#!"u8) || h.StartsWith(new byte[] { 0xCA, 0xFE, 0xBA, 0xBE }))
            return Detected.Refused;
        return Detected.Unknown;
    }

    /// <summary>Does the content fit the kind the extension claims?</summary>
    public static bool Fits(Detected detected, string kind) => kind switch
    {
        AttachmentKinds.Pdf => detected == Detected.Pdf,
        AttachmentKinds.Word or AttachmentKinds.Excel or AttachmentKinds.PowerPoint => detected == Detected.Zip,
        AttachmentKinds.Image => detected is Detected.Png or Detected.Jpeg,
        AttachmentKinds.Markdown or AttachmentKinds.Text or AttachmentKinds.Csv => detected == Detected.Unknown,
        _ => false,
    };
}

/// <summary>F9: strict UTF-8 text, no NUL or C0 controls except tab / CR / LF, ≤ 5 MB.</summary>
internal sealed class TextInspector : IFileInspector
{
    public const long MaxBytes = 5 * 1024 * 1024;
    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public IReadOnlyCollection<string> Kinds { get; } = [AttachmentKinds.Markdown, AttachmentKinds.Text, AttachmentKinds.Csv];

    public async Task<Error?> InspectAsync(string path, string kind, CancellationToken ct = default)
    {
        if (new FileInfo(path).Length > MaxBytes)
            return AttachmentErrors.InvalidText;
        var bytes = await File.ReadAllBytesAsync(path, ct);
        var span = bytes.AsSpan();
        if (span.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) span = span[3..];
        string text;
        try { text = Strict.GetString(span); }
        catch (DecoderFallbackException) { return AttachmentErrors.InvalidText; }
        foreach (var ch in text)
            if (ch < 0x20 && ch is not ('\t' or '\r' or '\n') || ch == 0x7F)
                return AttachmentErrors.InvalidText;
        return null;
    }
}

/// <summary>F12: header decodes, PNG / JPEG only, ≤ 50 megapixels, ≤ 20,000 px a side, no animation.</summary>
internal sealed class ImageInspector : IFileInspector
{
    public IReadOnlyCollection<string> Kinds { get; } = [AttachmentKinds.Image];

    public Task<Error?> InspectAsync(string path, string kind, CancellationToken ct = default)
    {
        using var codec = SKCodec.Create(path);
        if (codec is null || codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg))
            return Task.FromResult<Error?>(AttachmentErrors.InvalidImage);
        var (w, h) = (codec.Info.Width, codec.Info.Height);
        if (w <= 0 || h <= 0 || w > 20_000 || h > 20_000 || (long)w * h > 50_000_000 || codec.FrameCount > 1)
            return Task.FromResult<Error?>(AttachmentErrors.InvalidImage);
        return Task.FromResult<Error?>(null);
    }
}

/// <summary>
/// F10: Office Open XML packages. Zip bomb limits, safe entry names, no macros, ActiveX, OLE packages or external
/// template / frame / sub-document / OLE links. Hyperlinks stay allowed. Also decides Word / Excel / PowerPoint by content.
/// </summary>
internal sealed class OfficeZipInspector : IFileInspector
{
    public const int MaxEntries = 5000;
    public const long MaxUncompressed = 250L * 1024 * 1024;
    public const int MaxRatio = 100;

    private static readonly string[] RiskyRelationships = ["attachedTemplate", "oleObject", "frame", "subDocument", "package"];

    public IReadOnlyCollection<string> Kinds { get; } = [AttachmentKinds.Word, AttachmentKinds.Excel, AttachmentKinds.PowerPoint];

    public async Task<Error?> InspectAsync(string path, string kind, CancellationToken ct = default)
    {
        try
        {
            await using var file = File.OpenRead(path);
            using var zip = new ZipArchive(file, ZipArchiveMode.Read);
            if (zip.Entries.Count > MaxEntries) return AttachmentErrors.UnsafeOffice;
            long total = 0;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in zip.Entries)
            {
                var n = e.FullName;
                if (n.Contains("..", StringComparison.Ordinal) || n.StartsWith('/') || n.StartsWith('\\') || n.Contains(':'))
                    return AttachmentErrors.UnsafeOffice;
                total += e.Length;
                if (total > MaxUncompressed) return AttachmentErrors.UnsafeOffice;
                if (e.CompressedLength > 0 && e.Length / e.CompressedLength > MaxRatio) return AttachmentErrors.UnsafeOffice;
                if (e.CompressedLength == 0 && e.Length > 0) return AttachmentErrors.UnsafeOffice;
                var lower = n.ToLowerInvariant();
                if (lower.EndsWith("vbaproject.bin") || lower.EndsWith("vbadata.xml") || lower.Contains("activex/")
                    || (lower.Contains("embeddings/") && !lower.EndsWith(".xlsx") && !lower.EndsWith(".docx") && !lower.EndsWith(".pptx")
                        && !lower.EndsWith(".png") && !lower.EndsWith(".jpeg") && !lower.EndsWith(".jpg") && !lower.EndsWith(".emf")
                        && !lower.EndsWith(".wmf")))
                    return AttachmentErrors.UnsafeOffice;
                names.Add(n);
            }

            if (!names.Contains("[Content_Types].xml")) return AttachmentErrors.TypeMismatch;
            var detected = names.Contains("word/document.xml") ? AttachmentKinds.Word
                : names.Contains("xl/workbook.xml") ? AttachmentKinds.Excel
                : names.Contains("ppt/presentation.xml") ? AttachmentKinds.PowerPoint
                : null;
            if (detected != kind) return AttachmentErrors.TypeMismatch;

            var types = await ReadAsync(zip.GetEntry("[Content_Types].xml")!, ct);
            if (types.Contains("macroEnabled", StringComparison.OrdinalIgnoreCase) || types.Contains("vbaProject", StringComparison.OrdinalIgnoreCase)
                || types.Contains("ms-office.activeX", StringComparison.OrdinalIgnoreCase))
                return AttachmentErrors.UnsafeOffice;

            foreach (var rels in zip.Entries.Where(e => e.FullName.EndsWith(".rels", StringComparison.OrdinalIgnoreCase)))
                if (HasRiskyExternalLink(await ReadAsync(rels, ct)))
                    return AttachmentErrors.UnsafeOffice;
            return null;
        }
        catch (Exception e) when (e is InvalidDataException or IOException or XmlException or NotSupportedException)
        {
            return AttachmentErrors.UnsafeOffice;
        }
    }

    private static async Task<string> ReadAsync(ZipArchiveEntry entry, CancellationToken ct)
    {
        if (entry.Length > 10 * 1024 * 1024) throw new InvalidDataException("Part too large.");
        await using var s = entry.Open();
        using var reader = new StreamReader(s, Encoding.UTF8);
        return await reader.ReadToEndAsync(ct);
    }

    internal static bool HasRiskyExternalLink(string relsXml)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 10_000_000 };
        using var reader = XmlReader.Create(new StringReader(relsXml), settings);
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "Relationship")
                continue;
            var external = string.Equals(reader.GetAttribute("TargetMode"), "External", StringComparison.OrdinalIgnoreCase);
            var type = reader.GetAttribute("Type") ?? string.Empty;
            if (external && RiskyRelationships.Any(r => type.EndsWith("/" + r, StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        return false;
    }
}

/// <summary>
/// F11: the PDF must parse, not be encrypted, have ≤ 3,000 pages and no active content (JavaScript, launch actions,
/// embedded files, rich media, XFA forms, form submit / import, remote go-to, an open action that is not a page).
/// </summary>
internal sealed class PdfInspector : IFileInspector
{
    public const int MaxPages = 3000;

    private static readonly string[] ActiveNames =
        ["JavaScript", "JS", "Launch", "EmbeddedFiles", "EmbeddedFile", "RichMedia", "XFA", "SubmitForm", "ImportData", "GoToR", "GoToE"];

    public IReadOnlyCollection<string> Kinds { get; } = [AttachmentKinds.Pdf];

    public async Task<Error?> InspectAsync(string path, string kind, CancellationToken ct = default)
    {
        var bytes = await File.ReadAllBytesAsync(path, ct);
        if (ContainsActiveName(bytes))
            return AttachmentErrors.UnsafePdf;
        try
        {
            using var doc = PdfDocument.Open(bytes, new ParsingOptions { UseLenientParsing = false });
            if (doc.IsEncrypted) return AttachmentErrors.EncryptedPdf;
            if (doc.NumberOfPages is < 1 or > MaxPages) return AttachmentErrors.UnsafePdf;
            var catalog = doc.Structure.Catalog.CatalogDictionary;
            if (catalog.TryGet(NameToken.OpenAction, out var open) && open is DictionaryToken)
                return AttachmentErrors.UnsafePdf;   // an action dictionary; an array is "go to page"
            if (catalog.ContainsKey(NameToken.Aa))
                return AttachmentErrors.UnsafePdf;
            return null;
        }
        catch (PdfDocumentEncryptedException)
        {
            return AttachmentErrors.EncryptedPdf;
        }
        catch (Exception e) when (e is PdfDocumentFormatException or InvalidOperationException or ArgumentException or IndexOutOfRangeException
                                   or NullReferenceException or InvalidCastException or FormatException)
        {
            return AttachmentErrors.UnsafePdf;
        }
    }

    /// <summary>Looks for the names of active features anywhere in the file, decoding <c>#xx</c> escapes (/J#61vaScript).</summary>
    internal static bool ContainsActiveName(ReadOnlySpan<byte> pdf)
    {
        var name = new StringBuilder(32);
        for (var i = 0; i < pdf.Length; i++)
        {
            if (pdf[i] != (byte)'/') continue;
            name.Clear();
            var j = i + 1;
            while (j < pdf.Length && name.Length < 32)
            {
                var b = pdf[j];
                if (b == '#' && j + 2 < pdf.Length && IsHex(pdf[j + 1]) && IsHex(pdf[j + 2]))
                {
                    name.Append((char)Convert.ToByte(Encoding.ASCII.GetString(pdf.Slice(j + 1, 2)), 16));
                    j += 3;
                    continue;
                }
                if (b <= 0x20 || b is (byte)'/' or (byte)'[' or (byte)']' or (byte)'<' or (byte)'>' or (byte)'(' or (byte)')' or (byte)'{' or (byte)'}' or (byte)'%')
                    break;
                name.Append((char)b);
                j++;
            }
            if (name.Length > 0 && ActiveNames.Contains(name.ToString(), StringComparer.Ordinal))
                return true;
        }
        return false;

        static bool IsHex(byte b) => b is >= (byte)'0' and <= (byte)'9' or >= (byte)'a' and <= (byte)'f' or >= (byte)'A' and <= (byte)'F';
    }
}

/// <summary>Antivirus settings (F13, Q27). Off in Development and tests unless configured.</summary>
public sealed class AntivirusOptions
{
    public const string SectionName = "Antivirus";
    public const string ModeOff = "Off";
    public const string ModeOptional = "Optional";
    public const string ModeRequired = "Required";

    [RegularExpression("^(Off|Optional|Required)$")]
    public string Mode { get; set; } = ModeRequired;

    public string Host { get; set; } = "localhost";

    [Range(1, 65535)]
    public int Port { get; set; } = 3310;

    [Range(1, 600)]
    public int TimeoutSeconds { get; set; } = 60;
}

/// <summary>ClamAV <c>clamd</c> over TCP (nClam). Any failure to reach it is "unavailable", never "clean".</summary>
internal sealed class ClamAvScanner(IOptions<AntivirusOptions> options, ILogger<ClamAvScanner> logger) : IVirusScanner
{
    public string? Engine => "ClamAV";

    public async Task<ScanResult> ScanAsync(string path, CancellationToken ct = default)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(options.Value.TimeoutSeconds));
            var client = new nClam.ClamClient(options.Value.Host, options.Value.Port) { MaxStreamSize = 200L * 1024 * 1024 };
            var result = await client.SendAndScanFileAsync(path, timeout.Token);
            return result.Result switch
            {
                nClam.ClamScanResults.Clean => new ScanResult(ScanOutcome.Clean, "ClamAV"),
                nClam.ClamScanResults.VirusDetected => new ScanResult(ScanOutcome.Infected, "ClamAV",
                    result.InfectedFiles?.FirstOrDefault()?.VirusName),
                _ => new ScanResult(ScanOutcome.Unavailable, "ClamAV"),
            };
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(e, "Virus scanner not reachable");
            return new ScanResult(ScanOutcome.Unavailable, "ClamAV");
        }
    }
}

/// <summary>Antivirus turned off (Development / tests): files are kept as <c>skipped</c>.</summary>
internal sealed class NoOpVirusScanner : IVirusScanner
{
    public string? Engine => null;
    public Task<ScanResult> ScanAsync(string path, CancellationToken ct = default) => Task.FromResult(new ScanResult(ScanOutcome.Clean, "none"));
}

/// <summary>The pipeline (09 §4): quarantine → name → content type → deep check → antivirus. Any failure deletes the file.</summary>
internal sealed class FileValidationPipeline(
    IAttachmentFileStore store,
    IEnumerable<IFileInspector> inspectors,
    IVirusScanner scanner,
    IOptions<AntivirusOptions> antivirus) : IFileValidationPipeline
{
    /// <summary>At most 4 scans at once per API instance (10 P17): clamd stays responsive under a burst of uploads.</summary>
    private static readonly SemaphoreSlim ScanSlots = new(4, 4);

    public async Task<Result<ValidatedFile>> ValidateAsync(Stream content, string fileName, FileRules rules, CancellationToken ct = default)
    {
        var name = FileNameRules.Check(fileName);
        if (name.IsFailure) return name.Error;
        var kind = AttachmentKinds.ByExtension(name.Value.Extension);
        if (kind is null || !rules.AllowedKinds.Contains(kind.Key))
            return AttachmentErrors.TypeNotAllowed;

        var temp = await store.SaveTempAsync(content, rules.MaxBytes, ct);
        if (temp is null) return AttachmentErrors.FileTooLarge;
        var keep = false;
        try
        {
            if (temp.Size == 0) return AttachmentErrors.EmptyFile;

            var header = new byte[16];
            await using (var f = File.OpenRead(temp.Path))
                _ = await f.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, ct);
            var detected = FileSignature.Of(header);
            if (detected == FileSignature.Detected.Refused) return AttachmentErrors.TypeNotAllowed;
            if (!FileSignature.Fits(detected, kind.Key)) return AttachmentErrors.TypeMismatch;

            var inspector = inspectors.FirstOrDefault(i => i.Kinds.Contains(kind.Key));
            if (inspector is null) return AttachmentErrors.TypeNotAllowed;
            if (await inspector.InspectAsync(temp.Path, kind.Key, ct) is { } refused) return refused;

            var scanStatus = WorkItemAttachment.ScanSkipped;
            string? engine = null;
            if (antivirus.Value.Mode != AntivirusOptions.ModeOff && scanner.Engine is not null)
            {
                ScanResult scan;
                await ScanSlots.WaitAsync(ct);
                try { scan = await scanner.ScanAsync(temp.Path, ct); }
                finally { ScanSlots.Release(); }
                switch (scan.Outcome)
                {
                    case ScanOutcome.Infected:
                        return AttachmentErrors.Infected with { Metadata = new Dictionary<string, object?> { ["signature"] = scan.Signature } };
                    case ScanOutcome.Unavailable when antivirus.Value.Mode == AntivirusOptions.ModeRequired:
                        return AttachmentErrors.ScannerUnavailable;
                    case ScanOutcome.Unavailable:
                        scanStatus = WorkItemAttachment.ScanPending;
                        break;
                    default:
                        scanStatus = WorkItemAttachment.ScanClean;
                        engine = scan.Engine;
                        break;
                }
            }

            var contentType = ContentTypeOf(kind.Key, detected);
            keep = true;
            return new ValidatedFile(name.Value.Name, name.Value.Extension, kind.Key, contentType, temp.Size, temp.Sha256, temp.Path,
                scanStatus, engine);
        }
        finally
        {
            if (!keep) store.DeleteTemp(temp.Path);
        }
    }

    public static string ContentTypeOf(string kind, FileSignature.Detected detected) => kind switch
    {
        AttachmentKinds.Pdf => "application/pdf",
        AttachmentKinds.Word => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        AttachmentKinds.Excel => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        AttachmentKinds.PowerPoint => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        AttachmentKinds.Markdown => "text/markdown; charset=utf-8",
        AttachmentKinds.Csv => "text/csv; charset=utf-8",
        AttachmentKinds.Text => "text/plain; charset=utf-8",
        _ => detected == FileSignature.Detected.Png ? "image/png" : "image/jpeg",
    };
}
