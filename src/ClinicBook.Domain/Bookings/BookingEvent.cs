namespace ClinicBook.Domain.Bookings;

public enum BookingAction
{
    Created = 0,
    Rescheduled = 1,
    Cancelled = 2,
    Completed = 3,
    NoShow = 4,
}

/// <summary>Something that happened to a booking.</summary>
/// <param name="StartUtc">The booking's start time after the change.</param>
/// <param name="PreviousStartUtc">For reschedules: the start time before the change.</param>
public sealed record BookingEvent(
    Guid BookingId,
    BookingAction Action,
    Guid ActorUserId,
    DateTime AtUtc,
    DateTime StartUtc,
    DateTime? PreviousStartUtc,
    string? Reason)
{
    /// <summary>Changes the patient is told about by email.</summary>
    public bool NotifiesPatient => Action is BookingAction.Created or BookingAction.Rescheduled or BookingAction.Cancelled;
}
