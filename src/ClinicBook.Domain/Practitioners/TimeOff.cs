using ClinicBook.Domain.Errors;
using ClinicBook.Domain.Scheduling;

namespace ClinicBook.Domain.Practitioners;

/// <summary>
/// Time a practitioner is unavailable despite their weekly hours: leave, a holiday,
/// a training afternoon. Stored in UTC; may span several days.
/// </summary>
public sealed class TimeOff
{
    public const int ReasonMaxLength = 200;

    // Required by EF Core.
    private TimeOff()
    {
    }

    public TimeOff(Guid practitionerId, DateTime startUtc, DateTime endUtc, string? reason)
    {
        if (startUtc.Kind != DateTimeKind.Utc || endUtc.Kind != DateTimeKind.Utc)
        {
            throw new ArgumentException("Time-off times must be UTC.");
        }

        if (endUtc <= startUtc)
        {
            throw new DomainValidationException("end", "End must be after start.");
        }

        if (!SlotGrid.IsAligned(startUtc) || !SlotGrid.IsAligned(endUtc))
        {
            throw new DomainValidationException("start", $"Start and end must be on a {SlotGrid.Minutes}-minute boundary.");
        }

        Id = Guid.CreateVersion7();
        PractitionerId = practitionerId;
        StartUtc = startUtc;
        EndUtc = endUtc;
        Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
    }

    public Guid Id { get; private set; }

    public Guid PractitionerId { get; private set; }

    public DateTime StartUtc { get; private set; }

    public DateTime EndUtc { get; private set; }

    public string? Reason { get; private set; }

    public TimeRange Range => new(StartUtc, EndUtc);
}
