using ClinicBook.Domain.Errors;
using ClinicBook.Domain.Practitioners;

namespace ClinicBook.Domain.Scheduling;

/// <summary>Everything the calculator needs to know about one practitioner on one day.</summary>
/// <param name="Date">The day, in the clinic's local calendar.</param>
/// <param name="Duration">Length of the service being booked (a multiple of the slot grid).</param>
/// <param name="WorkingHours">The practitioner's weekly hours (all days; the right weekday is picked here).</param>
/// <param name="Blocked">Time off and existing active bookings, in UTC.</param>
/// <param name="EarliestStartUtc">Nothing may start before this (now + booking lead time).</param>
/// <param name="LatestStartUtc">Nothing may start after this (booking horizon).</param>
public sealed record SlotQuery(
    DateOnly Date,
    TimeSpan Duration,
    IReadOnlyCollection<WorkingHours> WorkingHours,
    IReadOnlyCollection<TimeRange> Blocked,
    DateTime EarliestStartUtc,
    DateTime LatestStartUtc);

/// <summary>
/// Computes bookable start times. Pure logic, no database, so every rule is unit-tested.
/// A start time is offered when the whole appointment fits inside one working interval,
/// touches no blocked time, and respects the lead time and horizon.
/// </summary>
public static class SlotCalculator
{
    public static IReadOnlyList<TimeRange> FreeSlots(SlotQuery query, ClinicTimeZone zone)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(zone);

        if (query.Duration <= TimeSpan.Zero || query.Duration.Ticks % SlotGrid.Size.Ticks != 0)
        {
            throw new ArgumentException("Duration must be a positive multiple of the slot grid.", nameof(query));
        }

        var slots = new List<TimeRange>();

        foreach (var interval in query.WorkingHours.Where(w => w.DayOfWeek == query.Date.DayOfWeek))
        {
            if (!TryToUtc(zone, query.Date, interval, out var shift))
            {
                continue; // the interval falls in a daylight-saving gap that day; offer nothing rather than guess
            }

            for (var start = shift.Start; start + query.Duration <= shift.End; start += SlotGrid.Size)
            {
                if (start < query.EarliestStartUtc || start > query.LatestStartUtc)
                {
                    continue;
                }

                var candidate = new TimeRange(start, start + query.Duration);
                if (!query.Blocked.Any(b => b.Overlaps(candidate)))
                {
                    slots.Add(candidate);
                }
            }
        }

        return [.. slots.OrderBy(s => s.Start).DistinctBy(s => s.Start)];
    }

    /// <summary>True if a booking for exactly this time would be offered.</summary>
    public static bool IsFree(SlotQuery query, ClinicTimeZone zone, DateTime startUtc) =>
        FreeSlots(query, zone).Any(s => s.Start == startUtc);

    private static bool TryToUtc(ClinicTimeZone zone, DateOnly date, WorkingHours interval, out TimeRange range)
    {
        try
        {
            range = new TimeRange(zone.ToUtc(date, interval.StartLocal), zone.ToUtc(date, interval.EndLocal));
            return true;
        }
        catch (Exception ex) when (ex is DomainValidationException or ArgumentException)
        {
            range = default;
            return false;
        }
    }
}
