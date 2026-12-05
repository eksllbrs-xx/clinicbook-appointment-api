using ClinicBook.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ClinicBook.Api.Infrastructure.Notifications;

/// <summary>
/// Background worker that sends due outbox messages, retrying failures with exponential backoff.
/// Delivery is at-least-once: if the process stops between sending and recording success,
/// the message is sent again on the next run. Designed for a single API instance (ADR-006).
/// </summary>
public sealed partial class OutboxProcessor(
    IServiceScopeFactory scopes,
    TimeProvider time,
    IOptions<NotificationOptions> options,
    ILogger<OutboxProcessor> logger) : BackgroundService
{
    /// <summary>Sends one batch of due messages and returns how many were attempted.</summary>
    public async Task<int> ProcessBatchAsync(CancellationToken ct)
    {
        var settings = options.Value;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var composer = scope.ServiceProvider.GetRequiredService<BookingEmailComposer>();
        var sender = scope.ServiceProvider.GetRequiredService<INotificationSender>();

        var now = time.GetUtcNow().UtcDateTime;
        var due = await db.OutboxMessages
            .Where(m => m.SentUtc == null && m.FailedUtc == null && m.NextAttemptUtc <= now)
            .OrderBy(m => m.Id)
            .Take(settings.BatchSize)
            .ToListAsync(ct);

        foreach (var message in due)
        {
            try
            {
                var email = await composer.ComposeAsync(message.ReadBookingEvent(), ct);
                await sender.SendAsync(email, ct);
                message.MarkSent(time.GetUtcNow().UtcDateTime);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                message.MarkAttemptFailed(time.GetUtcNow().UtcDateTime, ex.Message,
                    settings.MaxAttempts, TimeSpan.FromSeconds(settings.RetryBaseDelaySeconds));
                LogAttemptFailed(logger, ex, message.Id, message.Attempts, message.FailedUtc is not null);
            }

            // Saved per message, so one bad message never causes others to be re-sent.
            await db.SaveChangesAsync(ct);
        }

        return due.Count;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            LogDisabled(logger);
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(settings.PollIntervalSeconds), time);
        do
        {
            try
            {
                // Keep going while full batches come back, so a backlog drains quickly.
                while (await ProcessBatchAsync(stoppingToken) == settings.BatchSize)
                {
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // e.g. the database is briefly unavailable: log and try again on the next tick.
                LogBatchFailed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbox message {MessageId} failed on attempt {Attempts} (gave up: {GaveUp})")]
    private static partial void LogAttemptFailed(ILogger logger, Exception ex, long messageId, int attempts, bool gaveUp);

    [LoggerMessage(Level = LogLevel.Error, Message = "Outbox batch failed; retrying on the next poll")]
    private static partial void LogBatchFailed(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "Notification worker is disabled (Notifications:Enabled = false)")]
    private static partial void LogDisabled(ILogger logger);
}
