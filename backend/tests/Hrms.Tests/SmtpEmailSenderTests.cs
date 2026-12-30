using System.Net;
using System.Net.Sockets;
using System.Text;
using Hrms.Application.Abstractions.Notifications;
using Hrms.Application.Common;
using Hrms.Infrastructure.Notifications;
using MailKit.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using Route = Hrms.Infrastructure.Notifications.SmtpEmailSender.Route;

namespace Hrms.Tests;

/// <summary>Uses small mail servers on this computer; nothing is sent to the internet.</summary>
public sealed class SmtpEmailSenderTests
{
    private static readonly EmailMessage Message = new("person@example.test", "Hello", "<p>Welcome José</p>");

    private static SmtpEmailSender Sender(string? user, params int[] ports) => new(
        Options.Create(new EmailOptions { Host = "127.0.0.1", UseSsl = false, UserName = user, Password = "x", FromAddress = "hr@example.test" }),
        NullLogger<SmtpEmailSender>.Instance,
        ports.Select(p => new Route(p, SecureSocketOptions.None)).ToList());

    [Fact]
    public void WithEncryption_BothMailPortsAreTried_TheConfiguredOneFirst()
    {
        Assert.Equal(
            [new Route(587, SecureSocketOptions.StartTls), new Route(465, SecureSocketOptions.SslOnConnect)],
            SmtpEmailSender.RoutesFor(new EmailOptions { Port = 587, UseSsl = true }));
        Assert.Equal(
            [new Route(465, SecureSocketOptions.SslOnConnect), new Route(587, SecureSocketOptions.StartTls)],
            SmtpEmailSender.RoutesFor(new EmailOptions { Port = 465, UseSsl = true }));
        // Never falls back to an unencrypted connection.
        Assert.All(
            SmtpEmailSender.RoutesFor(new EmailOptions { Port = 2525, UseSsl = true }),
            r => Assert.Equal(SecureSocketOptions.StartTls, r.Security));
    }

    [Fact]
    public async Task WhenTheFirstPortIsCut_TheMessageGoesOutOnce_OnTheSecond()
    {
        using var cut = new FakeMailServer(cutConnection: true);
        using var good = new FakeMailServer();

        var result = await Sender(null, cut.Port, good.Port).SendAsync(Message);

        Assert.True(result.Delivered, result.Error);
        var mail = Assert.Single(good.Messages);
        Assert.Contains("person@example.test", mail);
        Assert.Contains("text/html", mail);
    }

    [Fact]
    public async Task WhenEveryPortIsCut_TheErrorNamesThePortsAndTheLikelyCause()
    {
        using var a = new FakeMailServer(cutConnection: true);
        using var b = new FakeMailServer(cutConnection: true);

        var result = await Sender(null, a.Port, b.Port).SendAsync(Message);

        Assert.False(result.Delivered);
        Assert.Contains("blocking outgoing mail", result.Error);
        Assert.Contains($"port {a.Port}", result.Error);
        Assert.Contains($"port {b.Port}", result.Error);
    }

    [Fact]
    public async Task WhenThePasswordIsRefused_ItSaysSo_AndDoesNotTryTheOtherPort()
    {
        using var refuses = new FakeMailServer(refuseLogin: true);
        using var other = new FakeMailServer();

        var result = await Sender("hr@example.test", refuses.Port, other.Port).SendAsync(Message);

        Assert.False(result.Delivered);
        Assert.Contains("Username and Password not accepted", result.Error);
        Assert.Equal(0, other.Connections);
    }

    private sealed class FakeMailServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly bool _cut;
        private readonly bool _refuseLogin;

        public FakeMailServer(bool cutConnection = false, bool refuseLogin = false)
        {
            _cut = cutConnection;
            _refuseLogin = refuseLogin;
            _listener.Start();
            _ = RunAsync();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public int Connections { get; private set; }
        public List<string> Messages { get; } = [];

        private async Task RunAsync()
        {
            try
            {
                while (true)
                {
                    using var tcp = await _listener.AcceptTcpClientAsync();
                    Connections++;
                    if (!_cut) await TalkAsync(tcp.GetStream());
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or IOException)
            {
                // The test is over.
            }
        }

        private async Task TalkAsync(NetworkStream stream)
        {
            using var reader = new StreamReader(stream, Encoding.UTF8);
            await using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\r\n" };
            await writer.WriteLineAsync("220 test");
            while (await reader.ReadLineAsync() is { } line)
            {
                if (line.StartsWith("EHLO")) await writer.WriteLineAsync("250-test\r\n250 AUTH PLAIN");
                else if (line.StartsWith("AUTH")) await writer.WriteLineAsync(_refuseLogin ? "535 5.7.8 Username and Password not accepted" : "235 ok");
                else if (line == "DATA")
                {
                    await writer.WriteLineAsync("354 go");
                    var text = new StringBuilder();
                    while (await reader.ReadLineAsync() is { } part && part != ".") text.AppendLine(part);
                    Messages.Add(text.ToString());
                    await writer.WriteLineAsync("250 accepted");
                }
                else if (line == "QUIT") { await writer.WriteLineAsync("221 bye"); return; }
                else await writer.WriteLineAsync("250 ok");
            }
        }

        public void Dispose() => _listener.Stop();
    }
}
