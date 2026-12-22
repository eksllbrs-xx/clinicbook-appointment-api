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
using Microsoft.Extensions.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace ClinicBook.Api.Features.Bookings;

/// <param name="StartUtc">A start time exactly as returned by GET /api/availability (UTC, ending in "Z").</param>
public sealed record CreateBookingRequest(
    Guid ServiceId,
    Guid PractitionerId,
    DateTime StartUtc,
    [property: StringLength(Booking.NotesMaxLength)] string? Notes);

public sealed record CancelBookingRequest([property: StringLength(Booking.CancellationReasonMaxLength)] string? Reason);

/// <param name="StartUtc">The new start, exactly as returned by GET /api/availability (UTC, ending in "Z").</param>
public sealed record RescheduleBookingRequest(DateTime StartUtc);

public sealed record BookingHistoryEntry(
    BookingAction Action, Guid ActorUserId, string? ActorName, DateTime AtUtc,
    DateTime StartUtc, DateTime? PreviousStartUtc, string? Reason);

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
        group.MapPost("/{id:guid}/cancel", Cancel)
            .WithSummary("Cancel a booking and free its time (patients: up to the cancellation window before the start)");
        group.MapPost("/{id:guid}/reschedule", Reschedule)
            .WithSummary("Move a booking to another free start time (patients: up to the cancellation window before the start)");
        group.MapPost("/{id:guid}/complete", Complete).RequireAuthorization(AuthServiceCollectionExtensions.StaffPolicy)
            .WithSummary("Mark an appointment as attended (practitioner or admin, once it has started)");
        group.MapPost("/{id:guid}/no-show", NoShow).RequireAuthorization(AuthServiceCollectionExtensions.StaffPolicy)
            .WithSummary("Mark that the patient did not come (practitioner or admin, once it has started)");
        group.MapGet("/{id:guid}/history", History).WithSummary("Audit trail: every change, who made it and when");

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
        IOptions<BookingOptions> options,
        CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var booking = await FindForChangeAsync(id, user, db, ct);
        if (booking is null)
        {
            return TypedResults.NotFound();
        }

        // Throws → 400 if not confirmed, or if a patient is inside the cancellation window.
        booking.Cancel(time.GetUtcNow().UtcDateTime, ActorOf(user), options.Value.CancellationWindow, request.Reason);

        if (await SaveAsync(db, tx, ct) is { } problem)
        {
            return problem;
        }

        return TypedResults.Ok(await QueryResponses(db, zone, db.Bookings.Where(b => b.Id == id)).SingleAsync(ct));
    }

    private static async Task<Results<Ok<BookingResponse>, NotFound, ValidationProblem, ProblemHttpResult>> Reschedule(
        Guid id,
        RescheduleBookingRequest request,
        ClaimsPrincipal user,
        ClinicDbContext db,
        AvailabilityService availability,
        ClinicTimeZone zone,
        TimeProvider time,
        IOptions<BookingOptions> options,
        CancellationToken ct)
    {
        if (request.StartUtc.Kind != DateTimeKind.Utc)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["startUtc"] = ["Send the start time in UTC, ending in 'Z', exactly as returned by /api/availability."],
            });
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var booking = await FindForChangeAsync(id, user, db, ct);
        if (booking is null)
        {
            return TypedResults.NotFound();
        }

        // The booking keeps its own length, even if the service's duration was edited since.
        var duration = booking.EndUtc - booking.StartUtc;

        // 1) Business rules (status, cancellation window, 15-minute grid) → 400 if broken.
        booking.Reschedule(new TimeRange(request.StartUtc, request.StartUtc + duration),
            time.GetUtcNow().UtcDateTime, ActorOf(user), options.Value.CancellationWindow);

        // 2) Friendly pre-check against the same rules as the availability search,
        //    ignoring this booking's current time (it is being given up).
        var localDate = DateOnly.FromDateTime(zone.ToLocal(request.StartUtc));
        var day = (await availability.GetFreeSlotsAsync(
            booking.ServiceId, duration, localDate, booking.PractitionerId, excludeBookingId: booking.Id, ct)).SingleOrDefault();
        if (day is null || !day.FreeSlots.Any(s => s.Start == request.StartUtc))
        {
            return SlotUnavailable();
        }

        // 3) The guarantee: newly claimed slot rows hit the same primary key as new bookings (ADR-002).
        if (await SaveAsync(db, tx, ct) is { } problem)
        {
            return problem;
        }

        return TypedResults.Ok(await QueryResponses(db, zone, db.Bookings.Where(b => b.Id == id)).SingleAsync(ct));
    }

    private static Task<Results<Ok<BookingResponse>, NotFound, ProblemHttpResult>> Complete(
        Guid id, ClaimsPrincipal user, ClinicDbContext db, ClinicTimeZone zone, TimeProvider time, CancellationToken ct) =>
        Close(id, user, db, zone, b => b.Complete(time.GetUtcNow().UtcDateTime, ActorOf(user)), ct);

    private static Task<Results<Ok<BookingResponse>, NotFound, ProblemHttpResult>> NoShow(
        Guid id, ClaimsPrincipal user, ClinicDbContext db, ClinicTimeZone zone, TimeProvider time, CancellationToken ct) =>
        Close(id, user, db, zone, b => b.MarkNoShow(time.GetUtcNow().UtcDateTime, ActorOf(user)), ct);

    private static async Task<Results<Ok<BookingResponse>, NotFound, ProblemHttpResult>> Close(
        Guid id, ClaimsPrincipal user, ClinicDbContext db, ClinicTimeZone zone, Action<Booking> change, CancellationToken ct)
    {
        // Staff policy on the route; VisibleTo limits practitioners to their own schedule.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var booking = await FindForChangeAsync(id, user, db, ct);
        if (booking is null)
        {
            return TypedResults.NotFound();
        }

        change(booking); // throws → 400 if not confirmed or not started yet

        if (await SaveAsync(db, tx, ct) is { } problem)
        {
            return problem;
        }

        return TypedResults.Ok(await QueryResponses(db, zone, db.Bookings.Where(b => b.Id == id)).SingleAsync(ct));
    }

    private static async Task<Results<Ok<List<BookingHistoryEntry>>, NotFound>> History(
        Guid id, ClaimsPrincipal user, ClinicDbContext db, CancellationToken ct)
    {
        if (!await (await VisibleTo(user, db, ct)).AnyAsync(b => b.Id == id, ct))
        {
            return TypedResults.NotFound();
        }

        var entries = await (
            from a in db.AuditEntries.AsNoTracking()
            where a.BookingId == id
            orderby a.Id
            join u in db.Users on a.ActorUserId equals u.Id into actors
            from actor in actors.DefaultIfEmpty()
            select new BookingHistoryEntry(a.Action, a.ActorUserId, actor == null ? null : actor.FullName,
                a.AtUtc, a.StartUtc, a.PreviousStartUtc, a.Reason))
            .ToListAsync(ct);

        return TypedResults.Ok(entries);
    }

    /// <summary>
    /// Locks the booking row, then loads the booking (tracked, with its slots) if the caller may see it; otherwise
    /// null → 404. Call inside a transaction. Simultaneous changes to one booking queue on the lock, and each one
    /// reads the booking only after the previous change committed (ADR-007).
    /// </summary>
    private static async Task<Booking?> FindForChangeAsync(Guid id, ClaimsPrincipal user, ClinicDbContext db, CancellationToken ct)
    {
        if (!await (await VisibleTo(user, db, ct)).AnyAsync(b => b.Id == id, ct))
        {
            return null;
        }

        await db.Database.SqlQuery<Guid>($"SELECT Id AS Value FROM bookings WHERE Id = {id} FOR UPDATE").ToListAsync(ct);
        return await db.Bookings.Include(b => b.Slots).SingleAsync(b => b.Id == id, ct);
    }

    private static BookingActor ActorOf(ClaimsPrincipal user) =>
        new(user.GetUserId(), IsStaff: user.IsAdmin() || user.IsInRole(nameof(UserRole.Practitioner)));

    /// <summary>
    /// Saves a change to an existing booking and commits; returns a 409 problem if it lost a race (nothing is
    /// committed), otherwise null.
    /// </summary>
    private static async Task<ProblemHttpResult?> SaveAsync(ClinicDbContext db, IDbContextTransaction tx, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return null;
        }
        catch (DbUpdateConcurrencyException)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Booking changed",
                detail: "The booking was changed by someone else at the same time. Reload it and try again.");
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation())
        {
            return SlotUnavailable();
        }
    }

    private static ProblemHttpResult SlotUnavailable() => TypedResults.Problem(
        statusCode: StatusCodes.Status409Conflict,
        title: "Slot not available",
        detail: "This time is no longer available. Please choose another slot from /api/availability.");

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
