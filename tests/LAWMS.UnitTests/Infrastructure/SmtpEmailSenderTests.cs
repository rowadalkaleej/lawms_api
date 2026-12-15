using System.Net;
using System.Net.Sockets;
using System.Text;
using Application.Abstractions.Email;
using AwesomeAssertions;
using Infrastructure.Email;
using Microsoft.Extensions.Options;

namespace LAWMS.UnitTests.Infrastructure;

/// <summary>Feature 04 Q13: the MailKit sender speaks plain SMTP to the configured host (minimal in-process server).</summary>
public sealed class SmtpEmailSenderTests
{
    [Fact]
    public async Task Sends_an_html_message_to_the_configured_server()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = RunServerAsync(listener);

        var sender = new SmtpEmailSender(Options.Create(new EmailOptions
        {
            Provider = EmailOptions.ProviderSmtp,
            Smtp = new SmtpSettings { Host = "127.0.0.1", Port = port, EnableSsl = false, From = "noreply@lawms.test" },
        }));
        await sender.SendAsync(new EmailMessage("person@lawms.test", "Hello", "<p>مرحبا</p>"), TestContext.Current.CancellationToken);

        var transcript = await server.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        listener.Stop();
        transcript.Should().Contain("MAIL FROM:<noreply@lawms.test>").And.Contain("RCPT TO:<person@lawms.test>")
            .And.Contain("Subject: Hello").And.Contain("text/html");
    }

    private static async Task<string> RunServerAsync(TcpListener listener)
    {
        using var client = await listener.AcceptTcpClientAsync();
        var stream = client.GetStream();
        var reader = new StreamReader(stream, Encoding.UTF8);
        var writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\r\n", AutoFlush = true };
        var log = new StringBuilder();
        await writer.WriteLineAsync("220 test ESMTP");
        var inData = false;
        while (await reader.ReadLineAsync() is { } line)
        {
            log.AppendLine(line);
            if (inData)
            {
                if (line == ".")
                {
                    inData = false;
                    await writer.WriteLineAsync("250 OK queued");
                }
                continue;
            }
            var cmd = line.Length >= 4 ? line[..4].ToUpperInvariant() : line.ToUpperInvariant();
            switch (cmd)
            {
                case "EHLO": await writer.WriteLineAsync("250-test"); await writer.WriteLineAsync("250 8BITMIME"); break;
                case "DATA": inData = true; await writer.WriteLineAsync("354 go"); break;
                case "QUIT": await writer.WriteLineAsync("221 bye"); return log.ToString();
                default: await writer.WriteLineAsync("250 OK"); break;
            }
        }
        return log.ToString();
    }
}
