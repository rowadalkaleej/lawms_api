using Application.Abstractions.Email;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace Infrastructure.Email;

/// <summary>
/// SMTP through MailKit (feature 04, Q13: <c>System.Net.Mail.SmtpClient</c> is not recommended for new code).
/// Port 465 uses TLS on connect; other ports use STARTTLS when <c>EnableSsl</c> is on. Same settings as before.
/// </summary>
internal sealed class SmtpEmailSender(IOptions<EmailOptions> options) : IEmailSender
{
    public async Task SendAsync(EmailMessage message, CancellationToken ct = default)
    {
        var smtp = options.Value.Smtp;
        var mail = new MimeMessage();
        mail.From.Add(MailboxAddress.Parse(smtp.From));
        mail.To.Add(MailboxAddress.Parse(message.To));
        mail.Subject = message.Subject;
        mail.Body = new BodyBuilder { HtmlBody = message.HtmlBody }.ToMessageBody();

        using var client = new SmtpClient();
        var security = !smtp.EnableSsl ? SecureSocketOptions.None
            : smtp.Port == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls;
        await client.ConnectAsync(smtp.Host, smtp.Port, security, ct);
        if (!string.IsNullOrEmpty(smtp.UserName))
            await client.AuthenticateAsync(smtp.UserName, smtp.Password ?? string.Empty, ct);
        await client.SendAsync(new MailKit.SendRequest(mail), ct);
        await client.DisconnectAsync(true, ct);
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
