using System.ComponentModel.DataAnnotations;

namespace ClinicBook.Api.Infrastructure.Notifications;

/// <summary>Outbox worker settings, bound from the "Notifications" configuration section.</summary>
public sealed class NotificationOptions
{
    public const string SectionName = "Notifications";

    /// <summary>Runs the background worker. Tests turn it off and drive the outbox directly.</summary>
    public bool Enabled { get; set; } = true;

    [Range(1, 3600)]
    public int PollIntervalSeconds { get; set; } = 5;

    [Range(1, 500)]
    public int BatchSize { get; set; } = 20;

    [Range(1, 20)]
    public int MaxAttempts { get; set; } = 5;

    /// <summary>Delay before the first retry; doubles after each failed attempt (capped at one hour).</summary>
    [Range(1, 3600)]
    public int RetryBaseDelaySeconds { get; set; } = 30;
}
