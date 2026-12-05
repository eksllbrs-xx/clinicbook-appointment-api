using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using ClinicBook.Api.Data;
using ClinicBook.Api.Infrastructure.Auth;
using ClinicBook.Domain.Catalog;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace ClinicBook.Api.Features.Services;

public sealed record ServiceRequest(
    [property: Required, StringLength(ClinicService.NameMaxLength, MinimumLength = 2)] string Name,
    [property: StringLength(ClinicService.DescriptionMaxLength)] string? Description,
    [property: Range(15, ClinicService.MaxDurationMinutes)] int DurationMinutes,
    [property: Range(0, 1_000_000)] decimal Price,
    bool IsActive = true);

public sealed record ServiceResponse(Guid Id, string Name, string? Description, int DurationMinutes, decimal Price, bool IsActive)
{
    public static ServiceResponse From(ClinicService s) =>
        new(s.Id, s.Name, s.Description, s.DurationMinutes, s.Price, s.IsActive);
}

public static class ServiceEndpoints
{
    public static IEndpointRouteBuilder MapServiceEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/services").WithTags("Services");

        group.MapGet("/", List).WithSummary("List bookable services (admins may include inactive ones)");
        group.MapGet("/{id:guid}", Get).WithSummary("Get one service");
        group.MapPost("/", Create).RequireAuthorization(AuthServiceCollectionExtensions.AdminOnlyPolicy)
            .WithSummary("Create a service (admin)");
        group.MapPut("/{id:guid}", Update).RequireAuthorization(AuthServiceCollectionExtensions.AdminOnlyPolicy)
            .WithSummary("Update or deactivate a service (admin)");

        return app;
    }

    private static async Task<List<ServiceResponse>> List(
        ClinicDbContext db, ClaimsPrincipal user, CancellationToken ct, bool includeInactive = false)
    {
        var query = db.Services.AsNoTracking();
        if (!(includeInactive && user.IsAdmin()))
        {
            query = query.Where(s => s.IsActive);
        }

        var services = await query.OrderBy(s => s.Name).ToListAsync(ct);
        return [.. services.Select(ServiceResponse.From)];
    }

    private static async Task<Results<Ok<ServiceResponse>, NotFound>> Get(
        Guid id, ClinicDbContext db, ClaimsPrincipal user, CancellationToken ct)
    {
        var service = await db.Services.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, ct);
        return service is null || (!service.IsActive && !user.IsAdmin())
            ? TypedResults.NotFound()
            : TypedResults.Ok(ServiceResponse.From(service));
    }

    private static async Task<Results<Created<ServiceResponse>, ProblemHttpResult>> Create(
        ServiceRequest request, ClinicDbContext db, CancellationToken ct)
    {
        var name = request.Name.Trim();
        if (await db.Services.AnyAsync(s => s.Name == name, ct))
        {
            return NameTaken();
        }

        var service = new ClinicService(name, request.Description, request.DurationMinutes, request.Price);
        if (!request.IsActive)
        {
            service.Update(name, request.Description, request.DurationMinutes, request.Price, isActive: false);
        }

        db.Services.Add(service);
        if (!await TrySaveAsync(db, ct))
        {
            return NameTaken();
        }

        return TypedResults.Created($"/api/services/{service.Id}", ServiceResponse.From(service));
    }

    private static async Task<Results<Ok<ServiceResponse>, NotFound, ProblemHttpResult>> Update(
        Guid id, ServiceRequest request, ClinicDbContext db, CancellationToken ct)
    {
        var service = await db.Services.SingleOrDefaultAsync(s => s.Id == id, ct);
        if (service is null)
        {
            return TypedResults.NotFound();
        }

        var name = request.Name.Trim();
        if (await db.Services.AnyAsync(s => s.Name == name && s.Id != id, ct))
        {
            return NameTaken();
        }

        service.Update(name, request.Description, request.DurationMinutes, request.Price, request.IsActive);
        return await TrySaveAsync(db, ct) ? TypedResults.Ok(ServiceResponse.From(service)) : NameTaken();
    }

    private static async Task<bool> TrySaveAsync(ClinicDbContext db, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            return false; // unique index on Name lost a race
        }
    }

    private static ProblemHttpResult NameTaken() => TypedResults.Problem(
        statusCode: StatusCodes.Status409Conflict,
        title: "Service name already exists",
        detail: "Another service already uses this name.");
}
