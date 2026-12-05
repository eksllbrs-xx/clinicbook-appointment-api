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

    [Fact]
    public void Cancelling_releases_the_slots_and_cannot_happen_twice()
    {
        var booking = NewBooking();

        booking.Cancel(Start.AddDays(-1), " Feeling better ");

        Assert.Equal(BookingStatus.Cancelled, booking.Status);
        Assert.Equal("Feeling better", booking.CancellationReason);
        Assert.Empty(booking.Slots);
        Assert.Throws<DomainValidationException>(() => booking.Cancel(Start.AddDays(-1), null));
    }
}
