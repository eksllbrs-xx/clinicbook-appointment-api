using ClinicBook.Domain.Catalog;
using ClinicBook.Domain.Errors;

namespace ClinicBook.UnitTests.Catalog;

public class ClinicServiceTests
{
    [Fact]
    public void Constructor_trims_text_and_starts_active()
    {
        var service = new ClinicService("  Dental cleaning ", "   ", 45, 1500.50m);

        Assert.Equal("Dental cleaning", service.Name);
        Assert.Null(service.Description);
        Assert.Equal(TimeSpan.FromMinutes(45), service.Duration);
        Assert.True(service.IsActive);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(20)]   // not a multiple of 15
    [InlineData(495)]  // longer than 8 hours
    public void Duration_must_fit_the_slot_grid(int minutes)
    {
        var ex = Assert.Throws<DomainValidationException>(() => new ClinicService("X-ray", null, minutes, 100m));
        Assert.True(ex.Errors.ContainsKey("DurationMinutes"));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(10.005)]
    public void Price_must_be_non_negative_with_two_decimals(double price)
    {
        Assert.Throws<DomainValidationException>(() => new ClinicService("X-ray", null, 15, (decimal)price));
    }
}
