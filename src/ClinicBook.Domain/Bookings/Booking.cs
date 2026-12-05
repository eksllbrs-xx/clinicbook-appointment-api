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

/// <summary>Who is changing a booking. Staff (practitioners and admins) are not bound by the patient cancellation window.</summary>
public sealed record BookingActor(Guid UserId, bool IsStaff);

/// <summary>
/// An appointment of a patient with a practitioner for one service.
/// While it is active it owns one <see cref="BookingSlot"/> per 15-minute block it covers.
/// The database's primary key on (PractitionerId, SlotStartUtc) is what makes double booking
/// impossible, even when two requests arrive at the same moment (ADR-002).
/// Every change is recorded as a <see cref="BookingEvent"/>; the data layer turns those into
/// audit rows and outgoing emails in the same transaction (ADR-006).
/// </summary>
public sealed class Booking
{
    public const int NotesMaxLength = 500;
    public const int CancellationReasonMaxLength = 200;

    private readonly List<BookingSlot> _slots = [];
    private readonly List<BookingEvent> _events = [];

    // Required by EF Core.
    private Booking()
    {
    }

    public Booking(Guid practitionerId, Guid patientId, Guid serviceId, TimeRange time, string? notes, DateTime createdUtc)
    {
        EnsureOnGrid(time);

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
        Record(BookingAction.Created, patientId, createdUtc, previousStartUtc: null, reason: null);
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

    /// <summary>Incremented by every change; used as an optimistic-concurrency token.</summary>
    public int Version { get; private set; }

    public IReadOnlyList<BookingSlot> Slots => _slots;

    /// <summary>Changes made since the booking was loaded or last saved.</summary>
    public IReadOnlyList<BookingEvent> Events => _events;

    public TimeRange Time => new(StartUtc, EndUtc);

    public bool IsActive => Status == BookingStatus.Confirmed;

    /// <summary>Cancels the booking and releases its slots so the time can be booked again.</summary>
    /// <param name="patientWindow">Patients cannot cancel later than this before the start. Staff can.</param>
    public void Cancel(DateTime nowUtc, BookingActor actor, TimeSpan patientWindow, string? reason)
    {
        EnsureConfirmed("cancelled");
        EnsureOutsideWindow(nowUtc, actor, patientWindow, "cancel");

        Status = BookingStatus.Cancelled;
        CancelledUtc = nowUtc;
        CancellationReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        _slots.Clear();
        Record(BookingAction.Cancelled, actor.UserId, nowUtc, previousStartUtc: null, CancellationReason);
    }

    /// <summary>
    /// Moves the booking to a new time. Slots shared by the old and the new time are kept and
    /// only the difference is written. Newly claimed slots hit the same primary key as a new
    /// booking, so a move onto time that someone else holds is rejected by the database.
    /// </summary>
    public void Reschedule(TimeRange newTime, DateTime nowUtc, BookingActor actor, TimeSpan patientWindow)
    {
        EnsureConfirmed("rescheduled");
        EnsureOutsideWindow(nowUtc, actor, patientWindow, "reschedule");
        EnsureOnGrid(newTime);
        if (newTime.Start == StartUtc && newTime.End == EndUtc)
        {
            throw new DomainValidationException("startUtc", "The booking is already at this time.");
        }

        var previousStart = StartUtc;
        var newBlocks = newTime.BlockStarts(SlotGrid.Size).ToHashSet();
        _slots.RemoveAll(s => !newBlocks.Contains(s.SlotStartUtc));
        var kept = _slots.Select(s => s.SlotStartUtc).ToHashSet();
        _slots.AddRange(newBlocks.Where(b => !kept.Contains(b)).Order().Select(b => new BookingSlot(PractitionerId, b, Id)));

        StartUtc = newTime.Start;
        EndUtc = newTime.End;
        Record(BookingAction.Rescheduled, actor.UserId, nowUtc, previousStart, reason: null);
    }

    /// <summary>Marks the appointment as attended. Only possible once it has started.</summary>
    public void Complete(DateTime nowUtc, BookingActor actor) => Close(BookingStatus.Completed, BookingAction.Completed, nowUtc, actor);

    /// <summary>Marks that the patient did not come. Only possible once the appointment has started.</summary>
    public void MarkNoShow(DateTime nowUtc, BookingActor actor) => Close(BookingStatus.NoShow, BookingAction.NoShow, nowUtc, actor);

    /// <summary>Called by the data layer once the events have been stored.</summary>
    public void ClearEvents() => _events.Clear();

    private void Close(BookingStatus status, BookingAction action, DateTime nowUtc, BookingActor actor)
    {
        EnsureConfirmed(status == BookingStatus.Completed ? "completed" : "marked as no-show");
        if (!actor.IsStaff)
        {
            throw new DomainValidationException("status", "Only the practitioner or an admin can close a booking.");
        }

        if (nowUtc < StartUtc)
        {
            throw new DomainValidationException("status", "A booking can only be closed once the appointment has started.");
        }

        // The slots stay: the time was used (or held) and must not be offered again.
        Status = status;
        Record(action, actor.UserId, nowUtc, previousStartUtc: null, reason: null);
    }

    private void EnsureConfirmed(string verb)
    {
        if (Status != BookingStatus.Confirmed)
        {
            throw new DomainValidationException("status", $"Only confirmed bookings can be {verb} (this one is {Status}).");
        }
    }

    private void EnsureOutsideWindow(DateTime nowUtc, BookingActor actor, TimeSpan patientWindow, string verb)
    {
        if (!actor.IsStaff && StartUtc - nowUtc < patientWindow)
        {
            throw new DomainValidationException("startUtc",
                $"Bookings can only be changed online up to {patientWindow.TotalHours:0.#} hours before the appointment. " +
                $"Please contact the clinic to {verb}.");
        }
    }

    private static void EnsureOnGrid(TimeRange time)
    {
        if (!SlotGrid.IsAligned(time.Start) || !SlotGrid.IsAligned(time.End))
        {
            throw new DomainValidationException("startUtc", $"Bookings must start and end on a {SlotGrid.Minutes}-minute boundary.");
        }
    }

    private void Record(BookingAction action, Guid actorId, DateTime atUtc, DateTime? previousStartUtc, string? reason)
    {
        if (action != BookingAction.Created)
        {
            Version++;
        }

        _events.Add(new BookingEvent(Id, action, actorId, atUtc, StartUtc, previousStartUtc, reason));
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
