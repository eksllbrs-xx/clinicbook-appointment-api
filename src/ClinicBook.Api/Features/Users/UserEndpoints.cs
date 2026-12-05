using System.ComponentModel.DataAnnotations;
using ClinicBook.Api.Data;
using ClinicBook.Api.Features.Auth;
using ClinicBook.Api.Infrastructure;
using ClinicBook.Api.Infrastructure.Auth;
using Microsoft.EntityFrameworkCore;

namespace ClinicBook.Api.Features.Users;

public static class UserEndpoints
{
    public static IEndpointRouteBuilder MapUserEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/users", ListUsers)
            .WithTags("Users")
            .RequireAuthorization(AuthServiceCollectionExtensions.AdminOnlyPolicy)
            .WithSummary("List all users (admin only), newest first");

        return app;
    }

    private static async Task<PagedResponse<UserResponse>> ListUsers(
        ClinicDbContext db,
        CancellationToken ct,
        [Range(1, int.MaxValue)] int page = 1,
        [Range(1, 100)] int pageSize = 20)
    {
        var query = db.Users.AsNoTracking();
        var total = await query.CountAsync(ct);
        var users = await query
            .OrderByDescending(u => u.CreatedUtc)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return new PagedResponse<UserResponse>([.. users.Select(UserResponse.From)], page, pageSize, total);
    }
}
