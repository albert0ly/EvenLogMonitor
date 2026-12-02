using System.Net;
using System.Net.Mail;
using System.Net.Sockets;
using System.Text;
using Xunit;

namespace EventLogMonitor.Tests;

public sealed class SmtpHealthTests
{
    [Fact]
    public async Task SmtpClientCanSendToTestServer()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        try
        {
            var smtpServer = AcceptSmtpAsync(listener, timeout.Token);
            using var client = new SmtpClient("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port)
            {
                EnableSsl = false,
                DeliveryMethod = SmtpDeliveryMethod.Network,
                UseDefaultCredentials = false
            };
            using var mail = new MailMessage("sender@example.com", "smtp-health@example.com", "probe", "body");

            await client.SendMailAsync(mail, timeout.Token);
            var message = await smtpServer;
            Assert.Contains("smtp-health@example.com", message);
        }
        finally
        {
            listener.Stop();
        }
    }

    private static async Task<string> AcceptSmtpAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        using var connection = await listener.AcceptTcpClientAsync(cancellationToken);
        using var stream = connection.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        using var writer = new StreamWriter(stream, Encoding.ASCII, leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };
        await writer.WriteLineAsync("220 localhost SMTP");
        var message = new StringBuilder();
        var inData = false;
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            if (inData)
            {
                if (line == ".")
                {
                    await writer.WriteLineAsync("250 accepted");
                    return message.ToString();
                }
                message.AppendLine(line);
                continue;
            }

            if (line.StartsWith("HELO", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("EHLO", StringComparison.OrdinalIgnoreCase))
            {
                await writer.WriteAsync("250-localhost\r\n250 AUTH LOGIN PLAIN\r\n");
                continue;
            }

            if (line.StartsWith("MAIL FROM", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("RCPT TO", StringComparison.OrdinalIgnoreCase))
            {
                await writer.WriteLineAsync("250 OK");
                continue;
            }

            if (line.StartsWith("DATA", StringComparison.OrdinalIgnoreCase))
            {
                await writer.WriteLineAsync("354 end with dot");
                inData = true;
                continue;
            }

            if (line.StartsWith("QUIT", StringComparison.OrdinalIgnoreCase))
            {
                await writer.WriteLineAsync("221 bye");
                return message.ToString();
            }

            await writer.WriteLineAsync("250 OK");
        }

        return message.ToString();
    }

}
