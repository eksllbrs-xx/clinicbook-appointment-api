using ClinicBook.Domain.Bookings;
using ClinicBook.Domain.Errors;
using ClinicBook.Domain.Scheduling;

namespace ClinicBook.UnitTests.Bookings;

public class BookingTests
{
    private static readonly DateTime Start = new(2027, 3, 15, 1, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Practitioner = Guid.NewGuid();

    private static Booking NewBooking(int minutes = 45) =>
        new(Practitioner, Guid.NewGuid(), Guid.NewGuid(), new TimeRange(Start, Start.AddMinutes(minutes)), "  First visit ", Start.AddDays(-2));

    [Fact]
    public void A_booking_occupies_one_slot_per_fifteen_minute_block()
    {
        var booking = NewBooking(45);

        Assert.Equal(BookingStatus.Confirmed, booking.Status);
        Assert.Equal("First visit", booking.Notes);
        Assert.Equal([Start, Start.AddMinutes(15), Start.AddMinutes(30)], booking.Slots.Select(s => s.SlotStartUtc));
        Assert.All(booking.Slots, s =>
        {
            Assert.Equal(Practitioner, s.PractitionerId);
            Assert.Equal(booking.Id, s.BookingId);
        });
    }

    [Fact]
    public void Overlapping_bookings_share_at_least_one_slot_key()
    {
        // This is the property the database primary key relies on (ADR-002).
        var first = NewBooking(45);
        var second = new Booking(Practitioner, Guid.NewGuid(), Guid.NewGuid(),
            new TimeRange(Start.AddMinutes(30), Start.AddMinutes(60)), null, Start.AddDays(-1));

        var shared = first.Slots.Select(s => (s.PractitionerId, s.SlotStartUtc))
            .Intersect(second.Slots.Select(s => (s.PractitionerId, s.SlotStartUtc)));

        Assert.Single(shared);
    }

    [Fact]
    public void Off_grid_times_are_rejected()
    {
        Assert.Throws<DomainValidationException>(() => new Booking(Practitioner, Guid.NewGuid(), Guid.NewGuid(),
            new TimeRange(Start.AddMinutes(5), Start.AddMinutes(35)), null, Start));
    }

    private static readonly TimeSpan Window = TimeSpan.FromHours(24);
    private static readonly BookingActor Patient = new(Guid.NewGuid(), IsStaff: false);
    private static readonly BookingActor Staff = new(Guid.NewGuid(), IsStaff: true);

    private static IEnumerable<DateTime> SlotStarts(Booking booking) => booking.Slots.Select(s => s.SlotStartUtc).Order();

    [Fact]
    public void Creating_a_booking_records_a_created_event()
    {
        var booking = NewBooking();

        var created = Assert.Single(booking.Events);
        Assert.Equal(BookingAction.Created, created.Action);
        Assert.Equal(booking.PatientId, created.ActorUserId);
        Assert.Equal(Start, created.StartUtc);
        Assert.True(created.NotifiesPatient);
    }

    [Fact]
    public void Cancelling_releases_the_slots_and_cannot_happen_twice()
    {
        var booking = NewBooking();

        booking.Cancel(Start.AddDays(-1), Patient, Window, " Feeling better ");

        Assert.Equal(BookingStatus.Cancelled, booking.Status);
        Assert.Equal("Feeling better", booking.CancellationReason);
        Assert.Empty(booking.Slots);
        Assert.Equal(BookingAction.Cancelled, booking.Events[^1].Action);
        Assert.Equal("Feeling better", booking.Events[^1].Reason);
        Assert.Throws<DomainValidationException>(() => booking.Cancel(Start.AddDays(-1), Patient, Window, null));
    }

    [Fact]
    public void Patients_cannot_cancel_inside_the_window_but_staff_can()
    {
        var booking = NewBooking();
        var lateNow = Start.AddHours(-23).AddMinutes(-59); // 23h59m before the start

        var error = Assert.Throws<DomainValidationException>(() => booking.Cancel(lateNow, Patient, Window, null));
        Assert.Contains("startUtc", error.Errors.Keys);
        Assert.Equal(BookingStatus.Confirmed, booking.Status);

        booking.Cancel(lateNow, Staff, Window, "Practitioner ill");
        Assert.Equal(BookingStatus.Cancelled, booking.Status);
    }

    [Fact]
    public void Exactly_at_the_window_boundary_a_patient_may_still_cancel()
    {
        var booking = NewBooking();

        booking.Cancel(Start - Window, Patient, Window, null);

        Assert.Equal(BookingStatus.Cancelled, booking.Status);
    }

    [Fact]
    public void Rescheduling_keeps_shared_slots_and_only_claims_the_difference()
    {
        var booking = NewBooking(45); // 01:00, 01:15, 01:30
        var shared = booking.Slots.Where(s => s.SlotStartUtc >= Start.AddMinutes(15)).ToList();
        booking.ClearEvents();

        booking.Reschedule(new TimeRange(Start.AddMinutes(15), Start.AddMinutes(60)), Start.AddDays(-2), Patient, Window);

        Assert.Equal([Start.AddMinutes(15), Start.AddMinutes(30), Start.AddMinutes(45)], SlotStarts(booking));
        // The overlapping blocks are the same objects, so only the difference is written.
        Assert.All(shared, s => Assert.Contains(s, booking.Slots));
        Assert.Equal(Start.AddMinutes(15), booking.StartUtc);
        Assert.Equal(Start.AddMinutes(60), booking.EndUtc);

        var moved = Assert.Single(booking.Events);
        Assert.Equal(BookingAction.Rescheduled, moved.Action);
        Assert.Equal(Start, moved.PreviousStartUtc);
        Assert.Equal(Start.AddMinutes(15), moved.StartUtc);
    }

    [Fact]
    public void Rescheduling_to_a_separate_time_replaces_all_slots()
    {
        var booking = NewBooking(30);
        var later = Start.AddDays(1);

        booking.Reschedule(new TimeRange(later, later.AddMinutes(30)), Start.AddDays(-2), Patient, Window);

        Assert.Equal([later, later.AddMinutes(15)], SlotStarts(booking));
        Assert.All(booking.Slots, s => Assert.Equal(booking.PractitionerId, s.PractitionerId));
    }

    [Fact]
    public void Rescheduling_follows_the_same_rules_as_cancelling()
    {
        var booking = NewBooking(30);
        var newTime = new TimeRange(Start.AddDays(1), Start.AddDays(1).AddMinutes(30));

        Assert.Throws<DomainValidationException>(() => booking.Reschedule(newTime, Start.AddHours(-2), Patient, Window));
        Assert.Throws<DomainValidationException>(() => booking.Reschedule(booking.Time, Start.AddDays(-2), Patient, Window));
        Assert.Throws<DomainValidationException>(() => booking.Reschedule(
            new TimeRange(Start.AddMinutes(5), Start.AddMinutes(35)), Start.AddDays(-2), Patient, Window));

        booking.Reschedule(newTime, Start.AddHours(-2), Staff, Window);
        booking.Cancel(Start.AddDays(-1), Patient, Window, null);
        Assert.Throws<DomainValidationException>(() => booking.Reschedule(
            new TimeRange(Start.AddDays(2), Start.AddDays(2).AddMinutes(30)), Start.AddDays(-1), Staff, Window));
    }

    [Fact]
    public void Completing_or_no_show_is_only_possible_for_staff_after_the_start()
    {
        var booking = NewBooking();

        Assert.Throws<DomainValidationException>(() => booking.Complete(Start.AddMinutes(-1), Staff));
        Assert.Throws<DomainValidationException>(() => booking.Complete(Start, Patient));

        booking.Complete(Start, Staff);

        Assert.Equal(BookingStatus.Completed, booking.Status);
        Assert.NotEmpty(booking.Slots); // the time was used; it must not be offered again
        Assert.Equal(BookingAction.Completed, booking.Events[^1].Action);
        Assert.False(booking.Events[^1].NotifiesPatient);
        Assert.Throws<DomainValidationException>(() => booking.MarkNoShow(Start.AddHours(1), Staff));
    }

    [Fact]
    public void A_no_show_is_recorded_with_who_marked_it()
    {
        var booking = NewBooking();

        booking.MarkNoShow(Start.AddMinutes(20), Staff);

        Assert.Equal(BookingStatus.NoShow, booking.Status);
        Assert.Equal(Staff.UserId, booking.Events[^1].ActorUserId);
    }

    [Fact]
    public void Every_change_increments_the_version()
    {
        var booking = NewBooking(30);
        Assert.Equal(0, booking.Version);

        booking.Reschedule(new TimeRange(Start.AddDays(1), Start.AddDays(1).AddMinutes(30)), Start.AddDays(-2), Patient, Window);
        booking.Cancel(Start.AddDays(-2), Patient, Window, null);

        Assert.Equal(2, booking.Version);
    }
}
