using ClinicBook.Api.Data;
using ClinicBook.Domain.Scheduling;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace ClinicBook.Api.Features.Availability;

public sealed record SlotResponse(DateTime StartUtc, DateTime EndUtc, DateTime StartLocal, DateTime EndLocal);

public sealed record PractitionerAvailability(Guid PractitionerId, string FullName, string Title, IReadOnlyList<SlotResponse> Slots);

public sealed record AvailabilityResponse(
    DateOnly Date, string TimeZone, Guid ServiceId, string ServiceName, int DurationMinutes,
    IReadOnlyList<PractitionerAvailability> Practitioners);

public static class AvailabilityEndpoints
{
    public static IEndpointRouteBuilder MapAvailabilityEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/availability", GetAvailability)
            .WithTags("Availability")
            .WithSummary("Free start times for a service on a date (clinic local date), per practitioner");
        return app;
    }

    private static async Task<Results<Ok<AvailabilityResponse>, NotFound>> GetAvailability(
        Guid serviceId,
        DateOnly date,
        ClinicDbContext db,
        AvailabilityService availability,
        ClinicTimeZone zone,
        CancellationToken ct,
        Guid? practitionerId = null)
    {
        var service = await db.Services.AsNoTracking().SingleOrDefaultAsync(s => s.Id == serviceId && s.IsActive, ct);
        if (service is null)
        {
            return TypedResults.NotFound();
        }

        var days = await availability.GetFreeSlotsAsync(service, date, practitionerId, ct);

        return TypedResults.Ok(new AvailabilityResponse(
            date, zone.Id, service.Id, service.Name, service.DurationMinutes,
            [.. days.Select(d => new PractitionerAvailability(
                d.Practitioner.Id,
                d.Practitioner.User.FullName,
                d.Practitioner.Title,
                [.. d.FreeSlots.Select(s => new SlotResponse(s.Start, s.End, zone.ToLocal(s.Start), zone.ToLocal(s.End)))]))]));
    }
}
