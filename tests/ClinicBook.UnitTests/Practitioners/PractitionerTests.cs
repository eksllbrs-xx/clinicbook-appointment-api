using ClinicBook.Domain.Catalog;
using ClinicBook.Domain.Errors;
using ClinicBook.Domain.Practitioners;
using ClinicBook.Domain.Users;

namespace ClinicBook.UnitTests.Practitioners;

public class PractitionerTests
{
    private static Practitioner NewPractitioner() =>
        new(new User("dr.reyes@clinic.test", "Dr. Reyes", UserRole.Practitioner, DateTime.UtcNow), "Dentist", null);

    private static WorkingHoursInterval Interval(DayOfWeek day, string start, string end) =>
        new(day, TimeOnly.Parse(start, System.Globalization.CultureInfo.InvariantCulture),
            TimeOnly.Parse(end, System.Globalization.CultureInfo.InvariantCulture));

    [Fact]
    public void ReplaceWorkingHours_accepts_split_shifts_and_back_to_back_intervals()
    {
        var p = NewPractitioner();

        p.ReplaceWorkingHours(
        [
            Interval(DayOfWeek.Monday, "13:00", "17:00"),
            Interval(DayOfWeek.Monday, "09:00", "12:00"),
            Interval(DayOfWeek.Tuesday, "09:00", "12:00"),
            Interval(DayOfWeek.Tuesday, "12:00", "15:30"),
        ]);

        Assert.Equal(4, p.WorkingHours.Count);
        Assert.Equal(new TimeOnly(9, 0), p.WorkingHours[0].StartLocal); // sorted by day, then start
    }

    [Fact]
    public void ReplaceWorkingHours_rejects_overlapping_intervals_on_the_same_day()
    {
        var p = NewPractitioner();

        var ex = Assert.Throws<DomainValidationException>(() => p.ReplaceWorkingHours(
        [
            Interval(DayOfWeek.Monday, "09:00", "12:00"),
            Interval(DayOfWeek.Monday, "11:30", "14:00"),
        ]));

        Assert.Contains("overlaps", ex.Errors["workingHours"].Single(), StringComparison.Ordinal);
    }

    [Fact]
    public void ReplaceWorkingHours_allows_the_same_times_on_different_days()
    {
        var p = NewPractitioner();

        p.ReplaceWorkingHours(
        [
            Interval(DayOfWeek.Monday, "09:00", "12:00"),
            Interval(DayOfWeek.Wednesday, "09:00", "12:00"),
        ]);

        Assert.Equal(2, p.WorkingHours.Count);
    }

    [Theory]
    [InlineData("12:00", "09:00")] // end before start
    [InlineData("09:00", "09:00")] // empty
    [InlineData("09:10", "12:00")] // not on the 15-minute grid
    public void ReplaceWorkingHours_rejects_invalid_intervals(string start, string end)
    {
        var p = NewPractitioner();

        Assert.Throws<DomainValidationException>(() =>
            p.ReplaceWorkingHours([Interval(DayOfWeek.Friday, start, end)]));
    }

    [Fact]
    public void A_rejected_schedule_leaves_the_existing_one_untouched()
    {
        var p = NewPractitioner();
        p.ReplaceWorkingHours([Interval(DayOfWeek.Monday, "09:00", "12:00")]);

        Assert.Throws<DomainValidationException>(() =>
            p.ReplaceWorkingHours([Interval(DayOfWeek.Monday, "12:00", "09:00")]));

        Assert.Single(p.WorkingHours);
    }

    [Fact]
    public void Constructor_requires_a_user_with_the_practitioner_role()
    {
        var patient = new User("pat@example.com", "Pat", UserRole.Patient, DateTime.UtcNow);

        Assert.Throws<ArgumentException>(() => new Practitioner(patient, "Dentist", null));
    }

    [Fact]
    public void SetServices_ignores_duplicates_and_Offers_reflects_the_list()
    {
        var p = NewPractitioner();
        var cleaning = new ClinicService("Cleaning", null, 45, 1500m);
        var checkup = new ClinicService("Check-up", null, 30, 800m);

        p.SetServices([cleaning, cleaning, checkup]);

        Assert.Equal(2, p.Services.Count);
        Assert.True(p.Offers(cleaning.Id));
        Assert.False(p.Offers(Guid.NewGuid()));
    }

    [Fact]
    public void TimeOff_requires_a_positive_aligned_range()
    {
        var start = new DateTime(2027, 3, 1, 1, 0, 0, DateTimeKind.Utc);

        Assert.Throws<DomainValidationException>(() => new TimeOff(Guid.NewGuid(), start, start, null));
        Assert.Throws<DomainValidationException>(() =>
            new TimeOff(Guid.NewGuid(), start.AddMinutes(5), start.AddHours(1), null));

        var ok = new TimeOff(Guid.NewGuid(), start, start.AddDays(3), "  Annual leave ");
        Assert.Equal("Annual leave", ok.Reason);
    }
}
