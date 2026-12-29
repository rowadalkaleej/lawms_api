using Application.Abstractions.Files;

namespace LAWMS.IntegrationTests.Infrastructure;

/// <summary>Test scanner (09 §12): the EICAR test string counts as infected; <see cref="Down"/> simulates clamd being unreachable.</summary>
public sealed class FakeVirusScanner : IVirusScanner
{
    public const string Eicar = @"X5O!P%@AP[4\PZX54(P^)7CC)7}$EICAR-STANDARD-ANTIVIRUS-TEST-FILE!$H+H*";

    public volatile bool Down;

    /// <summary>Runs after a file was read and before the answer goes back: what happens while a scan is running. Reset it to null afterwards.</summary>
    public Func<Task>? DuringScan { get; set; }

    public string? Engine => "FakeScanner";

    public async Task<ScanResult> ScanAsync(string path, CancellationToken ct = default)
    {
        var result = await ReadAsync(path, ct);
        if (DuringScan is { } run) await run();
        return result;
    }

    private async Task<ScanResult> ReadAsync(string path, CancellationToken ct)
    {
        if (Down)
            return new ScanResult(ScanOutcome.Unavailable, Engine!);
        // Streams like clamd INSTREAM: never loads the file (keeps the upload memory test honest).
        var marker = System.Text.Encoding.ASCII.GetBytes(Eicar);
        var buffer = new byte[64 * 1024 + marker.Length];
        var carry = 0;
        await using var file = File.OpenRead(path);
        int read;
        while ((read = await file.ReadAsync(buffer.AsMemory(carry, buffer.Length - carry), ct)) > 0)
        {
            var filled = carry + read;
            if (buffer.AsSpan(0, filled).IndexOf(marker) >= 0)
                return new ScanResult(ScanOutcome.Infected, Engine!, "Eicar-Test-Signature");
            carry = Math.Min(marker.Length - 1, filled);
            buffer.AsSpan(filled - carry, carry).CopyTo(buffer);
        }
        return new ScanResult(ScanOutcome.Clean, Engine!);
    }
}
