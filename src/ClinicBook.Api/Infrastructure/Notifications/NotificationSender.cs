namespace ClinicBook.Api.Infrastructure.Notifications;

public sealed record EmailMessage(string To, string Subject, string Body);

/// <summary>Delivers an email. Implementations should throw on failure so the outbox retries.</summary>
public interface INotificationSender
{
    Task SendAsync(EmailMessage message, CancellationToken ct);
}

/// <summary>
/// Development sender: writes the email to the log instead of sending it.
/// A real provider (SMTP, SendGrid, …) only needs another <see cref="INotificationSender"/>.
/// </summary>
public sealed partial class LoggingNotificationSender(ILogger<LoggingNotificationSender> logger) : INotificationSender
{
    public Task SendAsync(EmailMessage message, CancellationToken ct)
    {
        var recipient = Mask(message.To);
        LogEmail(logger, recipient, message.Subject, message.Body);
        return Task.CompletedTask;
    }

    /// <summary>"ana.cruz@example.com" → "a***@example.com", so logs do not collect addresses.</summary>
    internal static string Mask(string email)
    {
        var at = email.IndexOf('@', StringComparison.Ordinal);
        return at <= 0 ? "***" : $"{email[0]}***{email[at..]}";
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Email to {Recipient}: {Subject}\n{Body}")]
    private static partial void LogEmail(ILogger logger, string recipient, string subject, string body);
}
