using Hrms.Application.Abstractions.Notifications;
using Hrms.Application.Common;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Hrms.Infrastructure.Notifications;

/// <summary>
/// SMTP email sender. When SMTP is not configured (typical in development) the message is
/// logged as skipped and reported as <see cref="EmailResult.Skipped"/> so the invitation is
/// still recorded and can be resent — no mail server is required to complete onboarding.
/// </summary>
public sealed class SmtpEmailSender : IEmailSender
{
    /// <summary>One way to reach the mail server.</summary>
    internal sealed record Route(int Port, SecureSocketOptions Security);

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(12);

    private readonly EmailOptions _options;
    private readonly ILogger<SmtpEmailSender> _logger;
    private readonly IReadOnlyList<Route> _routes;

    public SmtpEmailSender(IOptions<EmailOptions> options, ILogger<SmtpEmailSender> logger)
        : this(options, logger, RoutesFor(options.Value))
    {
    }

    internal SmtpEmailSender(IOptions<EmailOptions> options, ILogger<SmtpEmailSender> logger, IReadOnlyList<Route> routes)
    {
        _options = options.Value;
        _logger = logger;
        _routes = routes;
    }

    /// <summary>
    /// The configured port first. Some networks cut port 587, because that conversation starts
    /// unencrypted, but let 465 through (or the reverse), so the other one is tried as well.
    /// The connection is always encrypted when UseSsl is on.
    /// </summary>
    internal static IReadOnlyList<Route> RoutesFor(EmailOptions options)
    {
        if (!options.UseSsl) return [new Route(options.Port, SecureSocketOptions.None)];

        var starttls = new Route(587, SecureSocketOptions.StartTls);
        var implicitTls = new Route(465, SecureSocketOptions.SslOnConnect);
        return options.Port switch
        {
            587 => [starttls, implicitTls],
            465 => [implicitTls, starttls],
            _ => [new Route(options.Port, SecureSocketOptions.StartTls)],
        };
    }

    public async Task<EmailResult> SendAsync(EmailMessage message, CancellationToken ct = default)
    {
        if (!_options.IsConfigured)
        {
            _logger.LogInformation(
                "Email delivery is disabled; message for {Recipient} was recorded but not sent.",
                Mask(message.To));
            return EmailResult.Skipped();
        }

        try
        {
            using var mail = new MimeMessage();
            mail.From.Add(new MailboxAddress(_options.FromName, _options.FromAddress));
            mail.To.Add(MailboxAddress.Parse(message.To));
            mail.Subject = message.Subject;
            mail.Body = new TextPart("html") { Text = message.HtmlBody };

            var failures = new List<string>();
            foreach (var route in _routes)
            {
                using var client = new SmtpClient { CheckCertificateRevocation = false };
                try
                {
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    limit.CancelAfter(ConnectTimeout);
                    await client.ConnectAsync(_options.Host, route.Port, route.Security, limit.Token);
                    if (!string.IsNullOrWhiteSpace(_options.UserName))
                    {
                        await client.AuthenticateAsync(_options.UserName, _options.Password ?? string.Empty, limit.Token);
                    }
                }
                catch (Exception ex) when (ex is not AuthenticationException && !ct.IsCancellationRequested)
                {
                    // Nothing was sent yet, so trying the other port cannot deliver the message twice.
                    _logger.LogWarning(ex, "The mail server could not be reached on port {Port}.", route.Port);
                    var reason = ex is OperationCanceledException ? "no answer in time" : ex.GetBaseException().Message.TrimEnd('.');
                    failures.Add($"port {route.Port}: {reason}");
                    continue;
                }

                await client.SendAsync(new SendRequest(mail), ct);
                try { await client.DisconnectAsync(true, ct); }
                catch (Exception ex) { _logger.LogDebug(ex, "The message was accepted, but the mail connection did not close cleanly."); }
                return EmailResult.Success();
            }

            return EmailResult.Failed(
                "The mail server could not be reached. A firewall, an antivirus or the hosting company is probably blocking outgoing mail on this server. "
                + $"({string.Join("; ", failures)})");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to send email to {Recipient}.", Mask(message.To));
            return EmailResult.Failed(ex.InnerException is null ? ex.Message : $"{ex.Message} {ex.GetBaseException().Message}");
        }
    }

    private static string Mask(string email)
    {
        var at = email.IndexOf('@');
        return at <= 1 ? "***" : $"{email[0]}***{email[at..]}";
    }
}
