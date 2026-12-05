using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using ClinicBook.Api.Data;
using ClinicBook.Api.Features.Availability;
using ClinicBook.Api.Infrastructure;
using ClinicBook.Api.Infrastructure.Auth;
using ClinicBook.Domain.Bookings;
using ClinicBook.Domain.Scheduling;
using ClinicBook.Domain.Users;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace ClinicBook.Api.Features.Bookings;

/// <param name="StartUtc">A start time exactly as returned by GET /api/availability (UTC, ending in "Z").</param>
public sealed record CreateBookingRequest(
    Guid ServiceId,
    Guid PractitionerId,
    DateTime StartUtc,
    [property: StringLength(Booking.NotesMaxLength)] string? Notes);

public sealed record CancelBookingRequest([property: StringLength(Booking.CancellationReasonMaxLength)] string? Reason);

public sealed record BookingResponse(
    Guid Id, BookingStatus Status,
    Guid ServiceId, string ServiceName,
    Guid PractitionerId, string PractitionerName,
    Guid PatientId, string PatientName,
    DateTime StartUtc, DateTime EndUtc, DateTime StartLocal, DateTime EndLocal,
    string? Notes, DateTime CreatedUtc, DateTime? CancelledUtc, string? CancellationReason);

public static class BookingEndpoints
{
    public static IEndpointRouteBuilder MapBookingEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/bookings").WithTags("Bookings").RequireAuthorization();

        group.MapPost("/", Create).RequireAuthorization(AuthServiceCollectionExtensions.PatientOnlyPolicy)
            .WithSummary("Book a free slot (patients). 409 if the slot was taken meanwhile.");
        group.MapGet("/", List).WithSummary("Bookings visible to the caller: own (patient), own schedule (practitioner) or all (admin)");
        group.MapGet("/{id:guid}", Get).WithSummary("One booking, if visible to the caller");
        group.MapPost("/{id:guid}/cancel", Cancel).WithSummary("Cancel a booking and free its time");

        return app;
    }

    private static async Task<Results<Created<BookingResponse>, ValidationProblem, ProblemHttpResult>> Create(
        CreateBookingRequest request,
        ClaimsPrincipal user,
        ClinicDbContext db,
        AvailabilityService availability,
        ClinicTimeZone zone,
        TimeProvider time,
        CancellationToken ct)
    {
        if (request.StartUtc.Kind != DateTimeKind.Utc)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["startUtc"] = ["Send the start time in UTC, ending in 'Z', exactly as returned by /api/availability."],
            });
        }

        var service = await db.Services.AsNoTracking().SingleOrDefaultAsync(s => s.Id == request.ServiceId && s.IsActive, ct);
        if (service is null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["serviceId"] = ["Unknown or inactive service."] });
        }

        // 1) Friendly pre-check with the same rules as the availability search:
        //    working hours, time off, lead time, horizon and existing bookings.
        var localDate = DateOnly.FromDateTime(zone.ToLocal(request.StartUtc));
        var day = (await availability.GetFreeSlotsAsync(service, localDate, request.PractitionerId, ct)).SingleOrDefault();
        if (day is null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["practitionerId"] = ["Unknown or inactive practitioner, or they do not offer this service."],
            });
        }

        if (!day.FreeSlots.Any(s => s.Start == request.StartUtc))
        {
            return SlotUnavailable();
        }

        var booking = new Booking(
            request.PractitionerId, user.GetUserId(), service.Id,
            new TimeRange(request.StartUtc, request.StartUtc + service.Duration),
            request.Notes, time.GetUtcNow().UtcDateTime);
        db.Bookings.Add(booking);

        // 2) The real guarantee: the booking and its slot rows are inserted in one transaction.
        //    If another request claimed any of the same (practitioner, 15-minute block) keys first,
        //    MySQL rejects the insert and nothing is saved.
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation())
        {
            return SlotUnavailable();
        }

        var created = await QueryResponses(db, zone, db.Bookings.Where(b => b.Id == booking.Id)).SingleAsync(ct);
        return TypedResults.Created($"/api/bookings/{booking.Id}", created);

        static ProblemHttpResult SlotUnavailable() => TypedResults.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "Slot not available",
            detail: "This time is no longer available. Please choose another slot from /api/availability.");
    }

    private static async Task<PagedResponse<BookingResponse>> List(
        ClaimsPrincipal user,
        ClinicDbContext db,
        ClinicTimeZone zone,
        CancellationToken ct,
        DateOnly? from = null,
        DateOnly? to = null,
        BookingStatus? status = null,
        Guid? practitionerId = null,
        [Range(1, int.MaxValue)] int page = 1,
        [Range(1, 100)] int pageSize = 20)
    {
        var query = await VisibleTo(user, db, ct);

        if (from is { } f)
        {
            var fromUtc = zone.ToUtc(f, TimeOnly.MinValue, "from");
            query = query.Where(b => b.EndUtc > fromUtc);
        }

        if (to is { } t)
        {
            var toUtc = zone.ToUtc(t.AddDays(1), TimeOnly.MinValue, "to");
            query = query.Where(b => b.StartUtc < toUtc);
        }

        if (status is { } s)
        {
            query = query.Where(b => b.Status == s);
        }

        if (practitionerId is { } pid)
        {
            query = query.Where(b => b.PractitionerId == pid);
        }

        var total = await query.CountAsync(ct);
        var ids = await query.OrderBy(b => b.StartUtc).Skip((page - 1) * pageSize).Take(pageSize).Select(b => b.Id).ToListAsync(ct);
        var items = await QueryResponses(db, zone, db.Bookings.Where(b => ids.Contains(b.Id))).ToListAsync(ct);

        return new PagedResponse<BookingResponse>([.. items.OrderBy(i => i.StartUtc)], page, pageSize, total);
    }

    private static async Task<Results<Ok<BookingResponse>, NotFound>> Get(
        Guid id, ClaimsPrincipal user, ClinicDbContext db, ClinicTimeZone zone, CancellationToken ct)
    {
        var visible = await (await VisibleTo(user, db, ct)).AnyAsync(b => b.Id == id, ct);
        if (!visible)
        {
            return TypedResults.NotFound(); // also for bookings that exist but belong to someone else
        }

        return TypedResults.Ok(await QueryResponses(db, zone, db.Bookings.Where(b => b.Id == id)).SingleAsync(ct));
    }

    private static async Task<Results<Ok<BookingResponse>, NotFound, ProblemHttpResult>> Cancel(
        Guid id,
        CancelBookingRequest request,
        ClaimsPrincipal user,
        ClinicDbContext db,
        ClinicTimeZone zone,
        TimeProvider time,
        CancellationToken ct)
    {
        var visible = await (await VisibleTo(user, db, ct)).AnyAsync(b => b.Id == id, ct);
        var booking = visible ? await db.Bookings.Include(b => b.Slots).SingleAsync(b => b.Id == id, ct) : null;
        if (booking is null)
        {
            return TypedResults.NotFound();
        }

        booking.Cancel(time.GetUtcNow().UtcDateTime, request.Reason); // throws → 400 if not confirmed

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Booking changed",
                detail: "The booking was changed by someone else at the same time. Reload it and try again.");
        }

        return TypedResults.Ok(await QueryResponses(db, zone, db.Bookings.Where(b => b.Id == id)).SingleAsync(ct));
    }

    /// <summary>Patients see their own bookings, practitioners their own schedule, admins everything.</summary>
    private static async Task<IQueryable<Booking>> VisibleTo(ClaimsPrincipal user, ClinicDbContext db, CancellationToken ct)
    {
        var bookings = db.Bookings.AsNoTracking();
        if (user.IsAdmin())
        {
            return bookings;
        }

        var userId = user.GetUserId();
        if (user.IsInRole(nameof(UserRole.Practitioner)))
        {
            var practitionerId = await db.Practitioners.Where(p => p.UserId == userId).Select(p => (Guid?)p.Id).SingleOrDefaultAsync(ct);
            return bookings.Where(b => b.PractitionerId == practitionerId);
        }

        return bookings.Where(b => b.PatientId == userId);
    }

    /// <summary>
    /// Joins bookings with names for the response. Filter <paramref name="bookings"/> before calling:
    /// EF cannot translate filters on the projected record.
    /// </summary>
    private static IQueryable<BookingResponse> QueryResponses(ClinicDbContext db, ClinicTimeZone zone, IQueryable<Booking> bookings) =>
        from b in bookings.AsNoTracking()
        join s in db.Services on b.ServiceId equals s.Id
        join p in db.Practitioners on b.PractitionerId equals p.Id
        join pu in db.Users on p.UserId equals pu.Id
        join patient in db.Users on b.PatientId equals patient.Id
        select new BookingResponse(
            b.Id, b.Status, s.Id, s.Name, p.Id, pu.FullName, patient.Id, patient.FullName,
            b.StartUtc, b.EndUtc,
            ConvertToLocal(zone, b.StartUtc), ConvertToLocal(zone, b.EndUtc),
            b.Notes, b.CreatedUtc, b.CancelledUtc, b.CancellationReason);

    // Called by EF in the final client-side projection.
    private static DateTime ConvertToLocal(ClinicTimeZone zone, DateTime utc) =>
        zone.ToLocal(DateTime.SpecifyKind(utc, DateTimeKind.Utc));
}
