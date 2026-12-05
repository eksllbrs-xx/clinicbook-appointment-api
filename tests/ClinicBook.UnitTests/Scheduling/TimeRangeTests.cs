using ClinicBook.Domain.Scheduling;

namespace ClinicBook.UnitTests.Scheduling;

public class TimeRangeTests
{
    private static DateTime Utc(int hour, int minute = 0) =>
        new(2027, 1, 15, hour, minute, 0, DateTimeKind.Utc);

    [Fact]
    public void Constructor_rejects_end_before_or_equal_to_start()
    {
        Assert.Throws<ArgumentException>(() => new TimeRange(Utc(10), Utc(10)));
        Assert.Throws<ArgumentException>(() => new TimeRange(Utc(10), Utc(9)));
    }

    [Fact]
    public void Constructor_rejects_non_utc_values()
    {
        var local = new DateTime(2027, 1, 15, 9, 0, 0, DateTimeKind.Local);
        Assert.Throws<ArgumentException>(() => new TimeRange(local, Utc(10)));
    }

    [Theory]
    [InlineData(9, 0, 10, 0, true)]    // identical
    [InlineData(9, 30, 10, 30, true)]  // partial overlap at the end
    [InlineData(8, 30, 9, 30, true)]   // partial overlap at the start
    [InlineData(9, 15, 9, 45, true)]   // fully inside
    [InlineData(10, 0, 11, 0, false)]  // back-to-back after
    [InlineData(8, 0, 9, 0, false)]    // back-to-back before
    [InlineData(11, 0, 12, 0, false)]  // separate
    public void Overlaps_treats_ranges_as_half_open(int sh, int sm, int eh, int em, bool expected)
    {
        var appointment = new TimeRange(Utc(9), Utc(10));
        var other = new TimeRange(Utc(sh, sm), Utc(eh, em));

        Assert.Equal(expected, appointment.Overlaps(other));
        Assert.Equal(expected, other.Overlaps(appointment));
    }

    [Fact]
    public void Contains_is_true_only_for_ranges_fully_inside()
    {
        var shift = new TimeRange(Utc(9), Utc(17));

        Assert.True(shift.Contains(new TimeRange(Utc(9), Utc(17))));
        Assert.True(shift.Contains(new TimeRange(Utc(12), Utc(13))));
        Assert.False(shift.Contains(new TimeRange(Utc(16, 30), Utc(17, 30))));
    }

    [Fact]
    public void BlockStarts_splits_into_fifteen_minute_blocks()
    {
        var range = new TimeRange(Utc(9), Utc(9, 45));

        var blocks = range.BlockStarts(TimeSpan.FromMinutes(15)).ToList();

        Assert.Equal([Utc(9), Utc(9, 15), Utc(9, 30)], blocks);
    }

    [Fact]
    public void BlockStarts_rejects_misaligned_ranges()
    {
        var misalignedStart = new TimeRange(Utc(9, 5), Utc(9, 35));
        var oddLength = new TimeRange(Utc(9), Utc(9, 20));

        Assert.Throws<InvalidOperationException>(() => misalignedStart.BlockStarts(TimeSpan.FromMinutes(15)).ToList());
        Assert.Throws<InvalidOperationException>(() => oddLength.BlockStarts(TimeSpan.FromMinutes(15)).ToList());
    }
}
