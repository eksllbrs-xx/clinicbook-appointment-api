using ClinicBook.Domain.Errors;
using ClinicBook.Domain.Scheduling;

namespace ClinicBook.Domain.Bookings;

public enum BookingStatus
{
    Confirmed = 0,
    Cancelled = 1,
    Completed = 2,
    NoShow = 3,
}

/// <summary>
/// An appointment of a patient with a practitioner for one service.
/// While it is active it owns one <see cref="BookingSlot"/> per 15-minute block it covers.
/// The database's primary key on (PractitionerId, SlotStartUtc) is what makes double booking
/// impossible, even when two requests arrive at the same moment (ADR-002).
/// </summary>
public sealed class Booking
{
    public const int NotesMaxLength = 500;
    public const int CancellationReasonMaxLength = 200;

    private readonly List<BookingSlot> _slots = [];

    // Required by EF Core.
    private Booking()
    {
    }

    public Booking(Guid practitionerId, Guid patientId, Guid serviceId, TimeRange time, string? notes, DateTime createdUtc)
    {
        if (!SlotGrid.IsAligned(time.Start) || !SlotGrid.IsAligned(time.End))
        {
            throw new DomainValidationException("startUtc", $"Bookings must start and end on a {SlotGrid.Minutes}-minute boundary.");
        }

        Id = Guid.CreateVersion7(createdUtc);
        PractitionerId = practitionerId;
        PatientId = patientId;
        ServiceId = serviceId;
        StartUtc = time.Start;
        EndUtc = time.End;
        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        Status = BookingStatus.Confirmed;
        CreatedUtc = createdUtc;

        _slots.AddRange(time.BlockStarts(SlotGrid.Size).Select(start => new BookingSlot(practitionerId, start, Id)));
    }

    public Guid Id { get; private set; }

    public Guid PractitionerId { get; private set; }

    public Guid PatientId { get; private set; }

    public Guid ServiceId { get; private set; }

    public DateTime StartUtc { get; private set; }

    public DateTime EndUtc { get; private set; }

    public string? Notes { get; private set; }

    public BookingStatus Status { get; private set; }

    public DateTime CreatedUtc { get; private set; }

    public DateTime? CancelledUtc { get; private set; }

    public string? CancellationReason { get; private set; }

    public IReadOnlyList<BookingSlot> Slots => _slots;

    public TimeRange Time => new(StartUtc, EndUtc);

    public bool IsActive => Status == BookingStatus.Confirmed;

    /// <summary>Cancels the booking and releases its slots so the time can be booked again.</summary>
    public void Cancel(DateTime nowUtc, string? reason)
    {
        if (Status != BookingStatus.Confirmed)
        {
            throw new DomainValidationException("status", $"Only confirmed bookings can be cancelled (this one is {Status}).");
        }

        Status = BookingStatus.Cancelled;
        CancelledUtc = nowUtc;
        CancellationReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        _slots.Clear();
    }
}

/// <summary>
/// "Practitioner P is busy during the 15 minutes starting at T." Primary key: (PractitionerId, SlotStartUtc).
/// </summary>
public sealed class BookingSlot
{
    // Required by EF Core.
    private BookingSlot()
    {
    }

    internal BookingSlot(Guid practitionerId, DateTime slotStartUtc, Guid bookingId)
    {
        PractitionerId = practitionerId;
        SlotStartUtc = slotStartUtc;
        BookingId = bookingId;
    }

    public Guid PractitionerId { get; private set; }

    public DateTime SlotStartUtc { get; private set; }

    public Guid BookingId { get; private set; }
}
