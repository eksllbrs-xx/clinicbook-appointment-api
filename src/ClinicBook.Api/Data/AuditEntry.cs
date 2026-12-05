using ClinicBook.Domain.Bookings;

namespace ClinicBook.Api.Data;

/// <summary>One row per change to a booking: who did what, and when. Never updated or deleted.</summary>
public sealed class AuditEntry
{
    // Required by EF Core.
    private AuditEntry()
    {
    }

    public AuditEntry(BookingEvent e)
    {
        BookingId = e.BookingId;
        Action = e.Action;
        ActorUserId = e.ActorUserId;
        AtUtc = e.AtUtc;
        StartUtc = e.StartUtc;
        PreviousStartUtc = e.PreviousStartUtc;
        Reason = e.Reason;
    }

    /// <summary>Auto-increment, so the order of changes is preserved even within the same millisecond.</summary>
    public long Id { get; private set; }

    public Guid BookingId { get; private set; }

    public BookingAction Action { get; private set; }

    public Guid ActorUserId { get; private set; }

    public DateTime AtUtc { get; private set; }

    public DateTime StartUtc { get; private set; }

    public DateTime? PreviousStartUtc { get; private set; }

    public string? Reason { get; private set; }
}
