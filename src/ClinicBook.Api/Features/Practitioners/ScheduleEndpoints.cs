using System.Security.Claims;
using ClinicBook.Api.Data;
using ClinicBook.Api.Infrastructure.Auth;
using ClinicBook.Domain.Practitioners;
using ClinicBook.Domain.Scheduling;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace ClinicBook.Api.Features.Practitioners;

/// <summary>Weekly working hours and time off. Editable by admins and by the practitioner themselves.</summary>
public static class ScheduleEndpoints
{
    public static IEndpointRouteBuilder MapScheduleEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/practitioners/{id:guid}").WithTags("Schedules");

        group.MapGet("/working-hours", GetWorkingHours).WithSummary("Weekly working hours in clinic local time");
        group.MapPut("/working-hours", ReplaceWorkingHours).RequireAuthorization()
            .WithSummary("Replace the weekly working hours (admin or the practitioner)");
        group.MapGet("/time-off", ListTimeOff).RequireAuthorization()
            .WithSummary("Time off overlapping a date range (admin or the practitioner)");
        group.MapPost("/time-off", AddTimeOff).RequireAuthorization()
            .WithSummary("Add time off, e.g. leave or a holiday (admin or the practitioner)");
        group.MapDelete("/time-off/{timeOffId:guid}", DeleteTimeOff).RequireAuthorization()
            .WithSummary("Remove time off (admin or the practitioner)");

        return app;
    }

    private static async Task<Results<Ok<WorkingHoursResponse>, NotFound>> GetWorkingHours(
        Guid id, ClinicDbContext db, ClinicTimeZone zone, CancellationToken ct)
    {
        var p = await db.Practitioners.AsNoTracking().Include(x => x.WorkingHours)
            .SingleOrDefaultAsync(x => x.Id == id && x.IsActive, ct);
        return p is null ? TypedResults.NotFound() : TypedResults.Ok(ToResponse(p, zone));
    }

    private static async Task<Results<Ok<WorkingHoursResponse>, NotFound, ForbidHttpResult>> ReplaceWorkingHours(
        Guid id, WorkingHoursRequest request, ClaimsPrincipal user, ClinicDbContext db, ClinicTimeZone zone, CancellationToken ct)
    {
        var p = await db.Practitioners.Include(x => x.WorkingHours).SingleOrDefaultAsync(x => x.Id == id, ct);
        if (p is null)
        {
            return TypedResults.NotFound();
        }

        if (!CanManage(user, p))
        {
            return TypedResults.Forbid();
        }

        // Throws DomainValidationException (→ 400) for overlaps or off-grid times.
        p.ReplaceWorkingHours([.. request.Intervals.Select(i => new WorkingHoursInterval(i.DayOfWeek, i.Start, i.End))]);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(ToResponse(p, zone));
    }

    private static async Task<Results<Ok<List<TimeOffResponse>>, NotFound, ForbidHttpResult>> ListTimeOff(
        Guid id, ClaimsPrincipal user, ClinicDbContext db, ClinicTimeZone zone, TimeProvider time,
        CancellationToken ct, DateOnly? from = null, DateOnly? to = null)
    {
        var p = await db.Practitioners.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (p is null)
        {
            return TypedResults.NotFound();
        }

        if (!CanManage(user, p))
        {
            return TypedResults.Forbid();
        }

        var today = DateOnly.FromDateTime(zone.ToLocal(time.GetUtcNow().UtcDateTime));
        var fromUtc = zone.ToUtc(from ?? today, TimeOnly.MinValue, "from");
        var toUtc = zone.ToUtc((to ?? (from ?? today).AddDays(90)).AddDays(1), TimeOnly.MinValue, "to");

        var items = await db.TimeOff.AsNoTracking()
            .Where(t => t.PractitionerId == id && t.StartUtc < toUtc && t.EndUtc > fromUtc)
            .OrderBy(t => t.StartUtc)
            .ToListAsync(ct);

        return TypedResults.Ok(items.Select(t => ToResponse(t, zone)).ToList());
    }

    private static async Task<Results<Created<TimeOffResponse>, NotFound, ForbidHttpResult, ValidationProblem, ProblemHttpResult>> AddTimeOff(
        Guid id, TimeOffRequest request, ClaimsPrincipal user, ClinicDbContext db, ClinicTimeZone zone, CancellationToken ct)
    {
        var p = await db.Practitioners.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (p is null)
        {
            return TypedResults.NotFound();
        }

        if (!CanManage(user, p))
        {
            return TypedResults.Forbid();
        }

        if (request.StartLocal.Kind != DateTimeKind.Unspecified || request.EndLocal.Kind != DateTimeKind.Unspecified)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["startLocal"] = [$"Send clinic local time without a UTC offset or 'Z' (clinic time zone: {zone.Id})."],
            });
        }

        var timeOff = new TimeOff(id,
            zone.ToUtc(request.StartLocal, "startLocal"),
            zone.ToUtc(request.EndLocal, "endLocal"),
            request.Reason);

        var overlaps = await db.TimeOff.AnyAsync(
            t => t.PractitionerId == id && t.StartUtc < timeOff.EndUtc && t.EndUtc > timeOff.StartUtc, ct);
        if (overlaps)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Overlapping time off",
                detail: "This period overlaps existing time off. Edit or remove that entry instead.");
        }

        db.TimeOff.Add(timeOff);
        await db.SaveChangesAsync(ct);
        return TypedResults.Created($"/api/practitioners/{id}/time-off/{timeOff.Id}", ToResponse(timeOff, zone));
    }

    private static async Task<Results<NoContent, NotFound, ForbidHttpResult>> DeleteTimeOff(
        Guid id, Guid timeOffId, ClaimsPrincipal user, ClinicDbContext db, CancellationToken ct)
    {
        var p = await db.Practitioners.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (p is null)
        {
            return TypedResults.NotFound();
        }

        if (!CanManage(user, p))
        {
            return TypedResults.Forbid();
        }

        var deleted = await db.TimeOff.Where(t => t.Id == timeOffId && t.PractitionerId == id).ExecuteDeleteAsync(ct);
        return deleted == 0 ? TypedResults.NotFound() : TypedResults.NoContent();
    }

    /// <summary>Admins manage everyone; a practitioner manages only their own schedule.</summary>
    private static bool CanManage(ClaimsPrincipal user, Practitioner p) =>
        user.IsAdmin() || user.FindUserId() == p.UserId;

    private static WorkingHoursResponse ToResponse(Practitioner p, ClinicTimeZone zone) => new(
        zone.Id,
        [.. p.WorkingHours.OrderBy(w => w.DayOfWeek).ThenBy(w => w.StartLocal)
            .Select(w => new WorkingHoursItem(w.DayOfWeek, w.StartLocal, w.EndLocal))]);

    private static TimeOffResponse ToResponse(TimeOff t, ClinicTimeZone zone) =>
        new(t.Id, t.StartUtc, t.EndUtc, zone.ToLocal(t.StartUtc), zone.ToLocal(t.EndUtc), t.Reason);
}
