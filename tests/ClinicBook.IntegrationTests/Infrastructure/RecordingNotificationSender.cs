using System.Collections.Concurrent;
using ClinicBook.Api.Infrastructure.Notifications;

namespace ClinicBook.IntegrationTests.Infrastructure;

/// <summary>Captures emails instead of sending them, and can simulate a failing mail provider.</summary>
public sealed class RecordingNotificationSender : INotificationSender
{
    private int _failuresLeft;

    public ConcurrentQueue<EmailMessage> Sent { get; } = new();

    /// <summary>Makes the next <paramref name="count"/> sends throw.</summary>
    public void FailNext(int count) => Interlocked.Exchange(ref _failuresLeft, count);

    public Task SendAsync(EmailMessage message, CancellationToken ct)
    {
        if (Interlocked.Decrement(ref _failuresLeft) >= 0)
        {
            throw new InvalidOperationException("Simulated mail provider outage");
        }

        Sent.Enqueue(message);
        return Task.CompletedTask;
    }
}
