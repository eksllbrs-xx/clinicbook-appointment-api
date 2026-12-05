using System.ComponentModel.DataAnnotations;
using ClinicBook.Api.Data;
using ClinicBook.Domain.Bookings;
using ClinicBook.Domain.Catalog;
using ClinicBook.Domain.Practitioners;
using ClinicBook.Domain.Scheduling;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ClinicBook.Api.Features.Availability;

/// <summary>Booking policy, bound from the "Booking" configuration section.</summary>
public sealed class BookingOptions
{
    public const string SectionName = "Booking";

    /// <summary>Bookings must start at least this long from now.</summary>
    [Range(0, 7 * 24 * 60)]
    public int LeadTimeMinutes { get; set; } = 60;

    /// <summary>Bookings can be made at most this many days ahead.</summary>
    [Range(1, 365)]
    public int HorizonDays { get; set; } = 60;

    /// <summary>Patients can cancel or reschedule online until this many hours before the start. Staff are exempt.</summary>
    [Range(0, 30 * 24)]
    public int CancellationWindowHours { get; set; } = 24;

    public TimeSpan CancellationWindow => TimeSpan.FromHours(CancellationWindowHours);
}

public sealed record PractitionerDay(Practitioner Practitioner, IReadOnlyList<TimeRange> FreeSlots);

/// <summary>
/// Loads what the <see cref="SlotCalculator"/> needs for one day from the database and runs it.
/// Used by the availability search and again by booking creation, so both apply identical rules.
/// </summary>
public sealed class AvailabilityService(
    ClinicDbContext db, ClinicTimeZone zone, TimeProvider time, IOptions<BookingOptions> options)
{
    public Task<IReadOnlyList<PractitionerDay>> GetFreeSlotsAsync(
        ClinicService service, DateOnly date, Guid? practitionerId, CancellationToken ct) =>
        GetFreeSlotsAsync(service.Id, service.Duration, date, practitionerId, excludeBookingId: null, ct);

    /// <param name="excludeBookingId">
    /// When rescheduling, the booking being moved: its own current time must not count as taken.
    /// </param>
    public async Task<IReadOnlyList<PractitionerDay>> GetFreeSlotsAsync(
        Guid serviceId, TimeSpan duration, DateOnly date, Guid? practitionerId, Guid? excludeBookingId, CancellationToken ct)
    {
        var dayStartUtc = zone.ToUtc(date, TimeOnly.MinValue, "date");
        var dayEndUtc = zone.ToUtc(date.AddDays(1), TimeOnly.MinValue, "date");

        var practitioners = await db.Practitioners.AsNoTracking()
            .Include(p => p.User)
            .Include(p => p.WorkingHours)
            .Where(p => p.IsActive && p.Services.Any(s => s.Id == serviceId))
            .Where(p => practitionerId == null || p.Id == practitionerId)
            .OrderBy(p => p.User.FullName)
            .ToListAsync(ct);
        var ids = practitioners.Select(p => p.Id).ToList();

        var timeOff = await db.TimeOff.AsNoTracking()
            .Where(t => ids.Contains(t.PractitionerId) && t.StartUtc < dayEndUtc && t.EndUtc > dayStartUtc)
            .Select(t => new { t.PractitionerId, t.StartUtc, t.EndUtc })
            .ToListAsync(ct);

        var bookings = await db.Bookings.AsNoTracking()
            .Where(b => ids.Contains(b.PractitionerId) && b.Status == BookingStatus.Confirmed
                && b.Id != excludeBookingId && b.StartUtc < dayEndUtc && b.EndUtc > dayStartUtc)
            .Select(b => new { b.PractitionerId, b.StartUtc, b.EndUtc })
            .ToListAsync(ct);

        var now = time.GetUtcNow().UtcDateTime;
        var earliest = now.AddMinutes(options.Value.LeadTimeMinutes);
        var latest = now.AddDays(options.Value.HorizonDays);

        return [.. practitioners.Select(p =>
        {
            var blocked = timeOff.Where(t => t.PractitionerId == p.Id).Select(t => new TimeRange(t.StartUtc, t.EndUtc))
                .Concat(bookings.Where(b => b.PractitionerId == p.Id).Select(b => new TimeRange(b.StartUtc, b.EndUtc)))
                .ToList();
            var query = new SlotQuery(date, duration, p.WorkingHours, blocked, earliest, latest);
            return new PractitionerDay(p, SlotCalculator.FreeSlots(query, zone));
        })];
    }
}
