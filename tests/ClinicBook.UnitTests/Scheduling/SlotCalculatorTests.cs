using ClinicBook.Domain.Practitioners;
using ClinicBook.Domain.Scheduling;
using ClinicBook.Domain.Users;

namespace ClinicBook.UnitTests.Scheduling;

public class SlotCalculatorTests
{
    private static readonly ClinicTimeZone Manila = new("Asia/Manila");

    // Monday 15 March 2027. Manila is UTC+8, so 09:00 local = 01:00 UTC.
    private static readonly DateOnly Monday = new(2027, 3, 15);

    private static IReadOnlyCollection<WorkingHours> Hours(params (DayOfWeek Day, int StartH, int StartM, int EndH, int EndM)[] intervals)
    {
        var p = new Practitioner(new User("dr@clinic.test", "Dr", UserRole.Practitioner, DateTime.UtcNow), "Dentist", null);
        p.ReplaceWorkingHours([.. intervals.Select(i =>
            new WorkingHoursInterval(i.Day, new TimeOnly(i.StartH, i.StartM), new TimeOnly(i.EndH, i.EndM)))]);
        return p.WorkingHours;
    }

    private static DateTime LocalUtc(int hour, int minute = 0) => Manila.ToUtc(Monday, new TimeOnly(hour, minute));

    private static TimeRange Local(int startH, int startM, int endH, int endM) => new(LocalUtc(startH, startM), LocalUtc(endH, endM));

    private static SlotQuery Query(
        int durationMinutes,
        IReadOnlyCollection<WorkingHours> hours,
        IReadOnlyCollection<TimeRange>? blocked = null,
        DateTime? earliest = null,
        DateTime? latest = null) =>
        new(Monday, TimeSpan.FromMinutes(durationMinutes), hours, blocked ?? [],
            earliest ?? DateTime.MinValue.ToUniversalTime(), latest ?? DateTime.MaxValue.ToUniversalTime());

    private static List<string> LocalStarts(IEnumerable<TimeRange> slots) =>
        [.. slots.Select(s => Manila.ToLocal(s.Start).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture))];

    [Fact]
    public void Offers_every_fifteen_minutes_while_the_whole_appointment_fits()
    {
        var slots = SlotCalculator.FreeSlots(Query(45, Hours((DayOfWeek.Monday, 9, 0, 10, 30))), Manila);

        // 45 minutes must end by 10:30, so the last start is 09:45.
        Assert.Equal(["09:00", "09:15", "09:30", "09:45"], LocalStarts(slots));
        Assert.All(slots, s => Assert.Equal(TimeSpan.FromMinutes(45), s.Duration));
    }

    [Fact]
    public void Appointments_never_span_the_break_between_split_shifts()
    {
        var hours = Hours((DayOfWeek.Monday, 9, 0, 10, 0), (DayOfWeek.Monday, 11, 0, 12, 0));

        var slots = SlotCalculator.FreeSlots(Query(60, hours), Manila);

        Assert.Equal(["09:00", "11:00"], LocalStarts(slots));
    }

    [Fact]
    public void Other_weekdays_are_ignored_and_a_day_off_has_no_slots()
    {
        var hours = Hours((DayOfWeek.Tuesday, 9, 0, 17, 0));

        Assert.Empty(SlotCalculator.FreeSlots(Query(30, hours), Manila));
    }

    [Fact]
    public void Existing_bookings_block_overlapping_starts_but_back_to_back_is_fine()
    {
        var hours = Hours((DayOfWeek.Monday, 9, 0, 11, 0));
        var booked = Local(9, 30, 10, 0);

        var slots = SlotCalculator.FreeSlots(Query(30, hours, [booked]), Manila);

        // 09:00 ends exactly when the booking starts; 10:00 starts exactly when it ends.
        Assert.Equal(["09:00", "10:00", "10:15", "10:30"], LocalStarts(slots));
    }

    [Fact]
    public void Time_off_removes_slots_it_touches()
    {
        var hours = Hours((DayOfWeek.Monday, 9, 0, 12, 0));
        var afternoonOff = Local(10, 0, 12, 0);

        var slots = SlotCalculator.FreeSlots(Query(60, hours, [afternoonOff]), Manila);

        Assert.Equal(["09:00"], LocalStarts(slots));
    }

    [Fact]
    public void Lead_time_and_horizon_limit_the_offered_starts()
    {
        var hours = Hours((DayOfWeek.Monday, 9, 0, 12, 0));

        var slots = SlotCalculator.FreeSlots(
            Query(30, hours, earliest: LocalUtc(10, 0), latest: LocalUtc(10, 30)), Manila);

        Assert.Equal(["10:00", "10:15", "10:30"], LocalStarts(slots));
    }

    [Fact]
    public void IsFree_matches_only_offered_start_times()
    {
        var query = Query(30, Hours((DayOfWeek.Monday, 9, 0, 10, 0)));

        Assert.True(SlotCalculator.IsFree(query, Manila, LocalUtc(9, 15)));
        Assert.False(SlotCalculator.IsFree(query, Manila, LocalUtc(9, 45))); // would end after 10:00
        Assert.False(SlotCalculator.IsFree(query, Manila, LocalUtc(9, 10))); // off the grid
    }

    [Fact]
    public void A_shift_inside_a_daylight_saving_gap_is_skipped_instead_of_guessed()
    {
        var newYork = new ClinicTimeZone("America/New_York");
        var p = new Practitioner(new User("dr@clinic.test", "Dr", UserRole.Practitioner, DateTime.UtcNow), "Dentist", null);
        p.ReplaceWorkingHours(
        [
            new WorkingHoursInterval(DayOfWeek.Sunday, new TimeOnly(2, 0), new TimeOnly(2, 45)), // does not exist on 14 Mar 2027
            new WorkingHoursInterval(DayOfWeek.Sunday, new TimeOnly(9, 0), new TimeOnly(9, 30)),
        ]);
        var query = new SlotQuery(new DateOnly(2027, 3, 14), TimeSpan.FromMinutes(15), p.WorkingHours, [],
            DateTime.MinValue.ToUniversalTime(), DateTime.MaxValue.ToUniversalTime());

        var slots = SlotCalculator.FreeSlots(query, newYork);

        Assert.Equal(2, slots.Count); // only 09:00 and 09:15
        Assert.All(slots, s => Assert.Equal(9, newYork.ToLocal(s.Start).Hour));
    }

    [Fact]
    public void Duration_must_fit_the_grid()
    {
        Assert.Throws<ArgumentException>(() =>
            SlotCalculator.FreeSlots(Query(20, Hours((DayOfWeek.Monday, 9, 0, 10, 0))), Manila));
    }
}
