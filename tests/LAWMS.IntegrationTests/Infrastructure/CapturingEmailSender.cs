using System.Collections.Concurrent;
using Application.Abstractions.Email;

namespace LAWMS.IntegrationTests.Infrastructure;

public sealed class CapturingEmailSender : IEmailSender
{
    private readonly ConcurrentQueue<EmailMessage> _sent = new();

    /// <summary>Addresses whose mail fails like a broken SMTP server (feature 04 retry tests).</summary>
    public ConcurrentDictionary<string, bool> FailingAddresses { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Task SendAsync(EmailMessage message, CancellationToken ct = default)
    {
        if (FailingAddresses.ContainsKey(message.To))
            throw new InvalidOperationException("SMTP 451 temporary failure (test)");
        _sent.Enqueue(message);
        return Task.CompletedTask;
    }

    /// <summary>Waits for background mail (audit alerts) to arrive.</summary>
    public async Task<IReadOnlyList<EmailMessage>> WaitForAsync(string email, int count = 1, int timeoutMs = 5000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (To(email).Count < count && DateTime.UtcNow < until)
            await Task.Delay(50);
        return To(email);
    }

    public IReadOnlyList<EmailMessage> To(string email) =>
        [.. _sent.Where(m => string.Equals(m.To, email, StringComparison.OrdinalIgnoreCase))];
}
