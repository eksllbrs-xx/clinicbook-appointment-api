using System.Security.Claims;
using ClinicBook.Api.Data;
using ClinicBook.Api.Infrastructure.Auth;
using ClinicBook.Domain.Practitioners;
using ClinicBook.Domain.Users;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace ClinicBook.Api.Features.Practitioners;

public static class PractitionerEndpoints
{
    public static IEndpointRouteBuilder MapPractitionerEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/practitioners").WithTags("Practitioners");
        const string admin = AuthServiceCollectionExtensions.AdminOnlyPolicy;

        group.MapGet("/", List).WithSummary("List practitioners, optionally only those offering a service");
        group.MapGet("/{id:guid}", Get).WithSummary("Get one practitioner");
        group.MapPost("/", Create).RequireAuthorization(admin)
            .WithSummary("Create a practitioner together with their sign-in account (admin)");
        group.MapPut("/{id:guid}", Update).RequireAuthorization(admin).WithSummary("Update profile or deactivate (admin)");
        group.MapPut("/{id:guid}/services", SetServices).RequireAuthorization(admin)
            .WithSummary("Replace the services a practitioner offers (admin)");

        return app;
    }

    internal static IQueryable<Practitioner> WithDetails(this IQueryable<Practitioner> query) =>
        query.Include(p => p.User).Include(p => p.Services);

    private static async Task<List<PractitionerResponse>> List(
        ClinicDbContext db, ClaimsPrincipal user, CancellationToken ct, Guid? serviceId = null, bool includeInactive = false)
    {
        var query = db.Practitioners.AsNoTracking().WithDetails();
        if (!(includeInactive && user.IsAdmin()))
        {
            query = query.Where(p => p.IsActive);
        }

        if (serviceId is { } sid)
        {
            query = query.Where(p => p.Services.Any(s => s.Id == sid));
        }

        var practitioners = await query.OrderBy(p => p.User.FullName).ToListAsync(ct);
        return [.. practitioners.Select(PractitionerResponse.From)];
    }

    private static async Task<Results<Ok<PractitionerResponse>, NotFound>> Get(
        Guid id, ClinicDbContext db, ClaimsPrincipal user, CancellationToken ct)
    {
        var p = await db.Practitioners.AsNoTracking().WithDetails().SingleOrDefaultAsync(x => x.Id == id, ct);
        return p is null || (!p.IsActive && !user.IsAdmin())
            ? TypedResults.NotFound()
            : TypedResults.Ok(PractitionerResponse.From(p));
    }

    private static async Task<Results<Created<PractitionerResponse>, ProblemHttpResult, ValidationProblem>> Create(
        CreatePractitionerRequest request,
        ClinicDbContext db,
        IPasswordHasher<User> hasher,
        TimeProvider time,
        CancellationToken ct)
    {
        var email = User.NormalizeEmail(request.Email);
        if (await db.Users.AnyAsync(u => u.Email == email, ct))
        {
            return EmailTaken();
        }

        var services = await LoadServicesAsync(db, request.ServiceIds ?? [], ct);
        if (services is null)
        {
            return UnknownServices();
        }

        // The account and the profile are saved together in one transaction (one SaveChanges).
        var account = new User(email, request.FullName, UserRole.Practitioner, time.GetUtcNow().UtcDateTime);
        account.SetPasswordHash(hasher.HashPassword(account, request.InitialPassword));
        var practitioner = new Practitioner(account, request.Title, request.Bio);
        practitioner.SetServices(services);
        db.Practitioners.Add(practitioner);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return EmailTaken();
        }

        return TypedResults.Created($"/api/practitioners/{practitioner.Id}", PractitionerResponse.From(practitioner));

        static ProblemHttpResult EmailTaken() => TypedResults.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "Email already registered",
            detail: "An account with this email already exists.");
    }

    private static async Task<Results<Ok<PractitionerResponse>, NotFound>> Update(
        Guid id, UpdatePractitionerRequest request, ClinicDbContext db, CancellationToken ct)
    {
        var p = await db.Practitioners.WithDetails().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (p is null)
        {
            return TypedResults.NotFound();
        }

        p.UpdateProfile(request.Title, request.Bio, request.IsActive);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(PractitionerResponse.From(p));
    }

    private static async Task<Results<Ok<PractitionerResponse>, NotFound, ValidationProblem>> SetServices(
        Guid id, SetServicesRequest request, ClinicDbContext db, CancellationToken ct)
    {
        var p = await db.Practitioners.WithDetails().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (p is null)
        {
            return TypedResults.NotFound();
        }

        var services = await LoadServicesAsync(db, request.ServiceIds, ct);
        if (services is null)
        {
            return UnknownServices();
        }

        p.SetServices(services);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(PractitionerResponse.From(p));
    }

    /// <returns>The services, or <c>null</c> if any id does not exist.</returns>
    private static async Task<List<Domain.Catalog.ClinicService>?> LoadServicesAsync(
        ClinicDbContext db, IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        var distinct = ids.Distinct().ToList();
        var services = await db.Services.Where(s => distinct.Contains(s.Id)).ToListAsync(ct);
        return services.Count == distinct.Count ? services : null;
    }

    private static ValidationProblem UnknownServices() => TypedResults.ValidationProblem(
        new Dictionary<string, string[]> { ["serviceIds"] = ["One or more services do not exist."] });
}
