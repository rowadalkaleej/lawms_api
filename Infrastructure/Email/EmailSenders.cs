using System.Net;
using System.Net.Mail;
using Application.Abstractions.Email;

namespace Infrastructure.Email;

internal sealed class SmtpEmailSender(IOptions<EmailOptions> options) : IEmailSender
{
    public async Task SendAsync(EmailMessage message, CancellationToken ct = default)
    {
        var smtp = options.Value.Smtp;
        using var client = new SmtpClient(smtp.Host, smtp.Port) { EnableSsl = smtp.EnableSsl };
        if (!string.IsNullOrEmpty(smtp.UserName))
            client.Credentials = new NetworkCredential(smtp.UserName, smtp.Password);

        using var mail = new MailMessage(smtp.From, message.To, message.Subject, message.HtmlBody) { IsBodyHtml = true };
        await client.SendMailAsync(mail, ct);
    }
}

/// <summary>Development sender. Logs only recipient and subject: the body may hold a reset link (R6).</summary>
internal sealed class LogOnlyEmailSender(ILogger<LogOnlyEmailSender> logger) : IEmailSender
{
    public Task SendAsync(EmailMessage message, CancellationToken ct = default)
    {
        logger.LogInformation("Email (not sent, LogOnly provider) to {Recipient}: {Subject}", message.To, message.Subject);
        return Task.CompletedTask;
    }
}
