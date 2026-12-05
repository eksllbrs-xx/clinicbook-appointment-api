using ClinicBook.Domain.Errors;
using ClinicBook.Domain.Scheduling;

namespace ClinicBook.UnitTests.Scheduling;

public class ClinicTimeZoneTests
{
    private static readonly ClinicTimeZone Manila = new("Asia/Manila");

    // New York has daylight saving, so it exercises the tricky cases.
    private static readonly ClinicTimeZone NewYork = new("America/New_York");

    [Fact]
    public void Manila_is_always_utc_plus_8()
    {
        var utc = Manila.ToUtc(new DateOnly(2027, 1, 15), new TimeOnly(9, 0));

        Assert.Equal(new DateTime(2027, 1, 15, 1, 0, 0, DateTimeKind.Utc), utc);
        Assert.Equal(DateTimeKind.Utc, utc.Kind);
        Assert.Equal(new DateTime(2027, 1, 15, 9, 0, 0), Manila.ToLocal(utc));
    }

    [Fact]
    public void The_same_local_time_maps_to_different_utc_times_across_daylight_saving()
    {
        var winter = NewYork.ToUtc(new DateOnly(2027, 1, 15), new TimeOnly(9, 0));
        var summer = NewYork.ToUtc(new DateOnly(2027, 7, 15), new TimeOnly(9, 0));

        Assert.Equal(14, winter.Hour); // UTC-5
        Assert.Equal(13, summer.Hour); // UTC-4
    }

    [Fact]
    public void A_time_skipped_by_spring_forward_is_rejected()
    {
        // 14 March 2027: clocks jump from 02:00 to 03:00 in New York.
        Assert.Throws<DomainValidationException>(() =>
            NewYork.ToUtc(new DateOnly(2027, 3, 14), new TimeOnly(2, 30)));
    }

    [Fact]
    public void A_time_repeated_by_fall_back_resolves_to_the_first_occurrence()
    {
        // 7 November 2027: 01:30 happens twice; the first is still daylight time (UTC-4).
        var utc = NewYork.ToUtc(new DateOnly(2027, 11, 7), new TimeOnly(1, 30));

        Assert.Equal(new DateTime(2027, 11, 7, 5, 30, 0, DateTimeKind.Utc), utc);
    }
}
