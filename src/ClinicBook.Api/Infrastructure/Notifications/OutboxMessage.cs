using System.Text.Json;
using System.Text.Json.Serialization;
using ClinicBook.Domain.Bookings;

namespace ClinicBook.Api.Infrastructure.Notifications;

/// <summary>
/// A notification waiting to be sent. It is written in the same transaction as the booking
/// change that caused it (transactional outbox, ADR-006), so a saved change always gets its
/// email and a rolled-back change never does. <see cref="OutboxProcessor"/> sends it later.
/// </summary>
public sealed class OutboxMessage
{
    public const string BookingEventType = "booking-event";
    public const int LastErrorMaxLength = 1000;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    // Required by EF Core.
    private OutboxMessage()
    {
        Type = string.Empty;
        Payload = string.Empty;
    }

    private OutboxMessage(string type, string payload, DateTime createdUtc)
    {
        Type = type;
        Payload = payload;
        CreatedUtc = createdUtc;
        NextAttemptUtc = createdUtc;
    }

    public long Id { get; private set; }

    public string Type { get; private set; }

    /// <summary>JSON describing what happened. The email is composed from it when sending.</summary>
    public string Payload { get; private set; }

    public DateTime CreatedUtc { get; private set; }

    public DateTime NextAttemptUtc { get; private set; }

    public int Attempts { get; private set; }

    public DateTime? SentUtc { get; private set; }

    /// <summary>Set when every attempt failed; the message is then left for a person to inspect.</summary>
    public DateTime? FailedUtc { get; private set; }

    public string? LastError { get; private set; }

    public static OutboxMessage For(BookingEvent e) =>
        new(BookingEventType, JsonSerializer.Serialize(e, JsonOptions), e.AtUtc);

    public BookingEvent ReadBookingEvent() =>
        JsonSerializer.Deserialize<BookingEvent>(Payload, JsonOptions)
        ?? throw new InvalidOperationException($"Outbox message {Id} has an empty payload.");

    public void MarkSent(DateTime nowUtc)
    {
        Attempts++;
        SentUtc = nowUtc;
        LastError = null;
    }

    /// <summary>Schedules a retry with exponential backoff, or gives up after <paramref name="maxAttempts"/>.</summary>
    public void MarkAttemptFailed(DateTime nowUtc, string error, int maxAttempts, TimeSpan baseDelay)
    {
        Attempts++;
        LastError = error.Length > LastErrorMaxLength ? error[..LastErrorMaxLength] : error;

        if (Attempts >= maxAttempts)
        {
            FailedUtc = nowUtc;
            return;
        }

        // base, 2×base, 4×base, … capped at one hour.
        var delay = TimeSpan.FromTicks(Math.Min(baseDelay.Ticks * (1L << (Attempts - 1)), TimeSpan.FromHours(1).Ticks));
        NextAttemptUtc = nowUtc + delay;
    }
}
