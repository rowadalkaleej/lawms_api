using System.IO.Compression;
using System.Text;
using Application.Abstractions.Files;
using AwesomeAssertions;
using Domain.Constants;
using Domain.Errors;
using Infrastructure.Files;
using LAWMS.Fixtures;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LAWMS.UnitTests.Files;

/// <summary>Attachment checks F7–F13 (09 §4, §12) against fixture files.</summary>
public sealed class FileValidationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "lawms-unit-files-" + Guid.NewGuid().ToString("N")[..10]);
    private readonly LocalAttachmentFileStore _store;

    public FileValidationTests()
    {
        _store = new LocalAttachmentFileStore(Options.Create(new AttachmentStorageOptions { AttachmentsPath = _root }),
            NullLogger<LocalAttachmentFileStore>.Instance);
        _store.EnsureWritable();
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private sealed class Scanner(ScanOutcome outcome) : IVirusScanner
    {
        public string? Engine => "test";
        public Task<ScanResult> ScanAsync(string path, CancellationToken ct = default) => Task.FromResult(new ScanResult(outcome, "test", "Sig"));
    }

    private FileValidationPipeline Pipeline(ScanOutcome scan = ScanOutcome.Clean, string mode = AntivirusOptions.ModeRequired) =>
        new(_store, [new PdfInspector(), new OfficeZipInspector(), new TextInspector(), new ImageInspector()], new Scanner(scan),
            Options.Create(new AntivirusOptions { Mode = mode }));

    private static readonly FileRules All = new(AttachmentKinds.All.Select(k => k.Key).ToHashSet(), 5 * 1024 * 1024);

    private async Task<string?> CodeAsync(byte[] content, string name, FileRules? rules = null, FileValidationPipeline? pipeline = null)
    {
        var result = await (pipeline ?? Pipeline()).ValidateAsync(new MemoryStream(content), name, rules ?? All, TestContext.Current.CancellationToken);
        if (result.IsSuccess)
            _store.DeleteTemp(result.Value.TempPath);
        return result.IsSuccess ? null : result.Error.Code;
    }

    private string[] Incoming() => Directory.GetFiles(Path.Combine(_root, "_incoming"));

    [Theory]
    [InlineData("report.pdf", true)]
    [InlineData("C:\\Users\\x\\report.pdf", true)]
    [InlineData("عقد التوريد.docx", true)]
    [InlineData("report.exe.pdf", false)]
    [InlineData("report\u202Efdp.exe", false)]
    [InlineData("CON.pdf", false)]
    [InlineData(".pdf", false)]
    [InlineData("report.pdf.", false)]
    [InlineData("rep<ort.pdf", false)]
    [InlineData("noextension", false)]
    [InlineData("macro.docm", false)]
    public void File_name_rules(string name, bool ok) => FileNameRules.Check(name).IsSuccess.Should().Be(ok, name);

    [Fact]
    public void Bidi_controls_are_dropped_not_kept()
    {
        var r = FileNameRules.Check("a\u202Bb.pdf");
        r.IsSuccess.Should().BeTrue();
        r.Value.Name.Should().Be("ab.pdf");
        FileNameRules.Rename("New name", ".pdf").Value.Should().Be("New name.pdf");
        FileNameRules.Rename("New name.exe", ".pdf").IsFailure.Should().BeTrue("the inner extension is a refused type");
        FileNameRules.Rename("../x", ".pdf").IsFailure.Should().BeTrue("a typed name is never a path");
    }

    [Fact]
    public async Task Clean_files_of_every_kind_pass()
    {
        (await CodeAsync(TestFiles.Pdf(), "a.pdf")).Should().BeNull();
        (await CodeAsync(TestFiles.Docx(), "a.docx")).Should().BeNull();
        (await CodeAsync(TestFiles.Docx(documentRels: TestFiles.HyperlinkRel), "links.docx")).Should().BeNull("hyperlinks are allowed");
        (await CodeAsync(TestFiles.Png(), "a.png")).Should().BeNull();
        (await CodeAsync(TestFiles.Text("# Title\n\nBody\twith tab\r\n"), "a.md")).Should().BeNull();
        (await CodeAsync(TestFiles.Text("a,b\n1,2\n"), "a.csv")).Should().BeNull();
        (await CodeAsync([0xEF, 0xBB, 0xBF, .. TestFiles.Text("نص عربي")], "a.txt")).Should().BeNull();
        Incoming().Should().BeEmpty();
    }

    [Fact]
    public async Task Content_must_match_the_extension_and_the_allowlist()
    {
        (await CodeAsync(TestFiles.Exe, "invoice.pdf")).Should().Be(AttachmentErrors.TypeNotAllowed.Code);
        (await CodeAsync(TestFiles.Pdf(), "invoice.png")).Should().Be(AttachmentErrors.TypeMismatch.Code);
        (await CodeAsync(TestFiles.Png(), "invoice.md")).Should().Be(AttachmentErrors.TypeMismatch.Code);
        (await CodeAsync(TestFiles.Docx(), "a.xlsx")).Should().Be(AttachmentErrors.TypeMismatch.Code);
        (await CodeAsync(TestFiles.Zip(new Dictionary<string, string> { ["a.txt"] = "x" }), "a.docx")).Should().Be(AttachmentErrors.TypeMismatch.Code);
        (await CodeAsync(TestFiles.Text("x"), "a.html")).Should().Be(AttachmentErrors.TypeNotAllowed.Code);
        (await CodeAsync(TestFiles.Pdf(), "a.pdf", new FileRules(new HashSet<string> { AttachmentKinds.Image }, 1000_000)))
            .Should().Be(AttachmentErrors.TypeNotAllowed.Code, "the admin turned PDFs off");
        Incoming().Should().BeEmpty("refused files never stay in quarantine");
    }

    [Fact]
    public async Task Size_is_counted_while_streaming()
    {
        (await CodeAsync([], "a.txt")).Should().Be(AttachmentErrors.EmptyFile.Code);
        (await CodeAsync(new byte[2000], "a.txt", new FileRules(All.AllowedKinds, 1000))).Should().Be(AttachmentErrors.FileTooLarge.Code);
        Incoming().Should().BeEmpty();
    }

    [Theory]
    [InlineData(new byte[] { 0x61, 0xFF, 0x62 })]   // invalid UTF-8
    [InlineData(new byte[] { 0x61, 0x00, 0x62 })]   // NUL
    [InlineData(new byte[] { 0x61, 0x07, 0x62 })]   // bell
    public async Task Text_must_be_clean_utf8(byte[] content) =>
        (await CodeAsync(content, "a.txt")).Should().Be(AttachmentErrors.InvalidText.Code);

    [Fact]
    public async Task Office_files_with_active_or_remote_content_are_refused()
    {
        var code = AttachmentErrors.UnsafeOffice.Code;
        (await CodeAsync(TestFiles.Docx(new Dictionary<string, string> { ["word/vbaProject.bin"] = "x" }), "m.docx")).Should().Be(code);
        (await CodeAsync(TestFiles.Docx(new Dictionary<string, string> { ["word/activeX/activeX1.xml"] = "<x/>" }), "ax.docx")).Should().Be(code);
        (await CodeAsync(TestFiles.Docx(new Dictionary<string, string> { ["word/embeddings/oleObject1.bin"] = "x" }), "ole.docx")).Should().Be(code);
        (await CodeAsync(TestFiles.Docx(documentRels: TestFiles.ExternalTemplateRel), "tpl.docx")).Should().Be(code);
        (await CodeAsync(TestFiles.Docx(contentTypesExtra: """<Override PartName="/x" ContentType="application/vnd.ms-word.document.macroEnabled.main+xml"/>"""), "ct.docx"))
            .Should().Be(code);
        (await CodeAsync(TestFiles.Docx(new Dictionary<string, string> { ["../evil.xml"] = "x" }), "path.docx")).Should().Be(code);
        (await CodeAsync(TestFiles.Docx(documentRels: "<!DOCTYPE x [<!ENTITY a \"b\">]><x/>"), "dtd.docx")).Should().Be(code);
    }

    [Fact]
    public async Task Zip_bombs_are_refused()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in new Dictionary<string, string>
                     {
                         ["[Content_Types].xml"] = "<Types/>",
                         ["word/document.xml"] = "<w:document/>",
                     })
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open());
                w.Write(text);
            }
            using var bomb = zip.CreateEntry("word/media/big.xml", CompressionLevel.SmallestSize).Open();
            bomb.Write(new byte[20 * 1024 * 1024]);
        }
        (await CodeAsync(ms.ToArray(), "bomb.docx")).Should().Be(AttachmentErrors.UnsafeOffice.Code);
    }

    [Theory]
    [InlineData("/OpenAction << /S /JavaScript /JS (app.alert(1)) >>")]
    [InlineData("/OpenAction << /S /Launch /F (calc.exe) >>")]
    [InlineData("/Names << /EmbeddedFiles 9 0 R >>")]
    [InlineData("/AcroForm << /XFA 9 0 R >>")]
    [InlineData("/AA << /O 9 0 R >>")]
    [InlineData("/OpenAction << /S /J#61vaScript /JS (x) >>")]
    public async Task Pdfs_with_active_content_are_refused(string catalog) =>
        (await CodeAsync(TestFiles.Pdf(catalog), "active.pdf")).Should().Be(AttachmentErrors.UnsafePdf.Code);

    [Fact]
    public async Task Pdf_open_action_to_a_page_is_fine_and_a_broken_pdf_is_not()
    {
        (await CodeAsync(TestFiles.Pdf("/OpenAction [3 0 R /Fit]"), "page.pdf")).Should().BeNull();
        (await CodeAsync("%PDF-1.4\nnot really a pdf"u8.ToArray(), "broken.pdf")).Should().Be(AttachmentErrors.UnsafePdf.Code);
    }

    [Fact]
    public async Task Images_must_decode_within_limits()
    {
        (await CodeAsync([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3], "broken.png")).Should().Be(AttachmentErrors.InvalidImage.Code);
        (await CodeAsync(TestFiles.Png(), "a.jpg")).Should().BeNull("PNG content with a .jpg name is still an image kind");
    }

    [Fact]
    public async Task Antivirus_refuses_infected_and_follows_the_mode_when_down()
    {
        (await CodeAsync(TestFiles.Pdf(), "a.pdf", pipeline: Pipeline(ScanOutcome.Infected))).Should().Be(AttachmentErrors.Infected.Code);
        (await CodeAsync(TestFiles.Pdf(), "a.pdf", pipeline: Pipeline(ScanOutcome.Unavailable))).Should().Be(AttachmentErrors.ScannerUnavailable.Code);

        var optional = await Pipeline(ScanOutcome.Unavailable, AntivirusOptions.ModeOptional).ValidateAsync(new MemoryStream(TestFiles.Pdf()), "a.pdf", All, TestContext.Current.CancellationToken);
        optional.Value.ScanStatus.Should().Be("pending");
        _store.DeleteTemp(optional.Value.TempPath);
        var off = await Pipeline(ScanOutcome.Infected, AntivirusOptions.ModeOff).ValidateAsync(new MemoryStream(TestFiles.Pdf()), "a.pdf", All, TestContext.Current.CancellationToken);
        off.Value.ScanStatus.Should().Be("skipped");
        _store.DeleteTemp(off.Value.TempPath);
        Incoming().Should().BeEmpty();
    }

    [Fact]
    public async Task Stored_files_use_server_names_and_are_read_only()
    {
        var temp = await _store.SaveTempAsync(new MemoryStream(Encoding.UTF8.GetBytes("hello")), 100, TestContext.Current.CancellationToken);
        temp!.Sha256.Should().Be("2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824");
        var key = _store.Commit(temp.Path, Guid.NewGuid(), new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc));
        key.Should().MatchRegex(@"^2026/12/[0-9a-f]{32}\.bin$");
        (await _store.HashAsync(key, TestContext.Current.CancellationToken)).Should().Be(temp.Sha256);
        if (!OperatingSystem.IsWindows())
            File.GetUnixFileMode(_store.PathOf(key)!).Should().Be(UnixFileMode.UserRead | UnixFileMode.GroupRead);
        var bad = () => _store.PathOf("../../etc/passwd");
        bad.Should().Throw<ArgumentException>();
        _store.Delete(key);
        _store.PathOf(key).Should().BeNull();
    }
}
