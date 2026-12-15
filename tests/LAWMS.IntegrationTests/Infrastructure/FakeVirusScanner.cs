using Application.Abstractions.Files;

namespace LAWMS.IntegrationTests.Infrastructure;

/// <summary>Test scanner (09 §12): the EICAR test string counts as infected; <see cref="Down"/> simulates clamd being unreachable.</summary>
public sealed class FakeVirusScanner : IVirusScanner
{
    public const string Eicar = @"X5O!P%@AP[4\PZX54(P^)7CC)7}$EICAR-STANDARD-ANTIVIRUS-TEST-FILE!$H+H*";

    public volatile bool Down;

    public string? Engine => "FakeScanner";

    public async Task<ScanResult> ScanAsync(string path, CancellationToken ct = default)
    {
        if (Down)
            return new ScanResult(ScanOutcome.Unavailable, Engine!);
        var text = await File.ReadAllTextAsync(path, ct);
        return text.Contains(Eicar, StringComparison.Ordinal)
            ? new ScanResult(ScanOutcome.Infected, Engine!, "Eicar-Test-Signature")
            : new ScanResult(ScanOutcome.Clean, Engine!);
    }
}
