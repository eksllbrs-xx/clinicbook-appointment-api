using ClinicBook.Domain.Errors;

namespace ClinicBook.Domain.Scheduling;

/// <summary>
/// Converts between the clinic's wall-clock time and UTC.
/// Staff think in local time ("Mondays 09:00–12:00"); the database stores UTC (ADR-004).
/// </summary>
public sealed class ClinicTimeZone
{
    public ClinicTimeZone(string timeZoneId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(timeZoneId);
        Zone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
    }

    public TimeZoneInfo Zone { get; }

    public string Id => Zone.Id;

    /// <summary>
    /// Converts a local wall-clock time to UTC.
    /// A time that does not exist (skipped by a daylight-saving jump) is rejected.
    /// A time that happens twice (clocks going back) resolves to the first occurrence.
    /// </summary>
    public DateTime ToUtc(DateTime local, string field = "time")
    {
        var unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);

        if (Zone.IsInvalidTime(unspecified))
        {
            throw new DomainValidationException(field,
                $"{unspecified:yyyy-MM-dd HH:mm} does not exist in {Id} (daylight-saving change).");
        }

        if (Zone.IsAmbiguousTime(unspecified))
        {
            // The first occurrence uses the larger (daylight) offset.
            var offset = Zone.GetAmbiguousTimeOffsets(unspecified).Max();
            return DateTime.SpecifyKind(unspecified - offset, DateTimeKind.Utc);
        }

        return TimeZoneInfo.ConvertTimeToUtc(unspecified, Zone);
    }

    public DateTime ToUtc(DateOnly date, TimeOnly time, string field = "time") =>
        ToUtc(date.ToDateTime(time), field);

    public DateTime ToLocal(DateTime utc)
    {
        if (utc.Kind != DateTimeKind.Utc)
        {
            throw new ArgumentException("Value must be UTC.", nameof(utc));
        }

        return TimeZoneInfo.ConvertTimeFromUtc(utc, Zone);
    }
}
