using ClinicBook.Domain.Errors;
using ClinicBook.Domain.Scheduling;

namespace ClinicBook.Domain.Catalog;

/// <summary>Something a patient can book, e.g. "Dental cleaning — 45 min".</summary>
public sealed class ClinicService
{
    public const int NameMaxLength = 100;
    public const int DescriptionMaxLength = 1000;
    public const int MaxDurationMinutes = 8 * 60;

    // Required by EF Core.
    private ClinicService()
    {
    }

    public ClinicService(string name, string? description, int durationMinutes, decimal price)
    {
        Id = Guid.CreateVersion7();
        Update(name, description, durationMinutes, price, isActive: true);
    }

    public Guid Id { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    public int DurationMinutes { get; private set; }

    public decimal Price { get; private set; }

    public bool IsActive { get; private set; }

    public TimeSpan Duration => TimeSpan.FromMinutes(DurationMinutes);

    public void Update(string name, string? description, int durationMinutes, decimal price, bool isActive)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        if (!SlotGrid.IsMultiple(durationMinutes) || durationMinutes > MaxDurationMinutes)
        {
            throw new DomainValidationException(nameof(DurationMinutes),
                $"Duration must be a multiple of {SlotGrid.Minutes} minutes, up to {MaxDurationMinutes} minutes.");
        }

        if (price < 0 || decimal.Round(price, 2) != price)
        {
            throw new DomainValidationException(nameof(Price), "Price must be zero or more, with at most 2 decimals.");
        }

        Name = name.Trim();
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        DurationMinutes = durationMinutes;
        Price = price;
        IsActive = isActive;
    }
}
