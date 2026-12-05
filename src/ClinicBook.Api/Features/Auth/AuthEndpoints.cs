using System.Security.Claims;
using ClinicBook.Api.Data;
using ClinicBook.Api.Infrastructure.Auth;
using ClinicBook.Domain.Users;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;

namespace ClinicBook.Api.Features.Auth;

public static class AuthEndpoints
{
    // One message for every sign-in failure (unknown email, wrong password, locked account),
    // so the endpoint cannot be used to discover which emails are registered.
    private const string InvalidCredentials = "Invalid email or password, or the account is temporarily locked.";

    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/auth")
            .WithTags("Auth")
            .RequireRateLimiting(AuthServiceCollectionExtensions.AuthRateLimitPolicy);

        group.MapPost("/register", Register).WithSummary("Create a patient account");
        group.MapPost("/login", Login).WithSummary("Sign in and receive an access token and a refresh token");
        group.MapPost("/refresh", Refresh).WithSummary("Exchange a refresh token for a new token pair (single use)");
        group.MapPost("/logout", Logout).RequireAuthorization().WithSummary("Revoke a refresh token and its family");
        group.MapGet("/me", Me).RequireAuthorization().WithSummary("The signed-in user");

        return app;
    }

    private static async Task<Results<Created<UserResponse>, ProblemHttpResult>> Register(
        RegisterRequest request,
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

        var user = new User(email, request.FullName, UserRole.Patient, time.GetUtcNow().UtcDateTime);
        user.SetPasswordHash(hasher.HashPassword(user, request.Password));
        db.Users.Add(user);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Two sign-ups with the same email at the same moment: the unique index wins.
            return EmailTaken();
        }

        return TypedResults.Created("/api/auth/me", UserResponse.From(user));

        static ProblemHttpResult EmailTaken() => TypedResults.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "Email already registered",
            detail: "An account with this email already exists.");
    }

    private static async Task<Results<Ok<AuthResponse>, ProblemHttpResult>> Login(
        LoginRequest request,
        ClinicDbContext db,
        IPasswordHasher<User> hasher,
        TokenService tokens,
        IOptions<AuthOptions> authOptions,
        TimeProvider time,
        CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var email = User.NormalizeEmail(request.Email);
        var user = await db.Users.SingleOrDefaultAsync(u => u.Email == email, ct);

        if (user is null || user.IsLockedOut(now))
        {
            return Unauthorized();
        }

        var result = hasher.VerifyHashedPassword(user, user.PasswordHash, request.Password);
        if (result == PasswordVerificationResult.Failed)
        {
            var options = authOptions.Value;
            user.RegisterFailedLogin(now, options.MaxFailedLogins, TimeSpan.FromMinutes(options.LockoutMinutes));
            await db.SaveChangesAsync(ct);
            return Unauthorized();
        }

        if (result == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.SetPasswordHash(hasher.HashPassword(user, request.Password));
        }

        user.RegisterSuccessfulLogin();
        var response = IssueTokens(db, tokens, user, familyId: Guid.CreateVersion7(now), now);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(response);

        static ProblemHttpResult Unauthorized() => TypedResults.Problem(
            statusCode: StatusCodes.Status401Unauthorized,
            title: "Sign-in failed",
            detail: InvalidCredentials);
    }

    private static async Task<Results<Ok<AuthResponse>, ProblemHttpResult>> Refresh(
        RefreshRequest request,
        ClinicDbContext db,
        TokenService tokens,
        TimeProvider time,
        CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var hash = TokenService.HashRefreshToken(request.RefreshToken);
        var stored = await db.RefreshTokens.AsNoTracking().SingleOrDefaultAsync(t => t.TokenHash == hash, ct);

        if (stored is null || stored.IsExpired(now))
        {
            return InvalidToken();
        }

        if (stored.UsedUtc is not null || stored.RevokedUtc is not null)
        {
            // Reuse of an old token means it may have been stolen: kill the whole family.
            await RevokeFamilyAsync(db, stored.FamilyId, now, ct);
            return InvalidToken();
        }

        // Claim the token atomically. If two requests race with the same token,
        // only one UPDATE matches "UsedUtc IS NULL"; the loser is treated as reuse.
        var claimed = await db.RefreshTokens
            .Where(t => t.Id == stored.Id && t.UsedUtc == null && t.RevokedUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedUtc, now), ct);
        if (claimed == 0)
        {
            await RevokeFamilyAsync(db, stored.FamilyId, now, ct);
            return InvalidToken();
        }

        var user = await db.Users.SingleAsync(u => u.Id == stored.UserId, ct);
        var response = IssueTokens(db, tokens, user, stored.FamilyId, now);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(response);

        static ProblemHttpResult InvalidToken() => TypedResults.Problem(
            statusCode: StatusCodes.Status401Unauthorized,
            title: "Invalid refresh token",
            detail: "The refresh token is invalid, expired or already used. Please sign in again.");
    }

    private static async Task<NoContent> Logout(
        RefreshRequest request,
        ClaimsPrincipal principal,
        ClinicDbContext db,
        TimeProvider time,
        CancellationToken ct)
    {
        var userId = GetUserId(principal);
        var hash = TokenService.HashRefreshToken(request.RefreshToken);
        var familyId = await db.RefreshTokens
            .Where(t => t.TokenHash == hash && t.UserId == userId)
            .Select(t => (Guid?)t.FamilyId)
            .SingleOrDefaultAsync(ct);

        if (familyId is { } family)
        {
            await RevokeFamilyAsync(db, family, time.GetUtcNow().UtcDateTime, ct);
        }

        // Idempotent: logging out twice, or with an unknown token, is not an error.
        return TypedResults.NoContent();
    }

    private static async Task<Results<Ok<UserResponse>, NotFound>> Me(
        ClaimsPrincipal principal,
        ClinicDbContext db,
        CancellationToken ct)
    {
        var userId = GetUserId(principal);
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId, ct);
        return user is null ? TypedResults.NotFound() : TypedResults.Ok(UserResponse.From(user));
    }

    private static AuthResponse IssueTokens(ClinicDbContext db, TokenService tokens, User user, Guid familyId, DateTime now)
    {
        var access = tokens.CreateAccessToken(user);
        var refresh = tokens.CreateRefreshToken();
        db.RefreshTokens.Add(new RefreshToken(user.Id, refresh.Hash, familyId, now, refresh.ExpiresUtc));
        return new AuthResponse(access.Value, access.ExpiresUtc, refresh.Value, refresh.ExpiresUtc);
    }

    private static Task<int> RevokeFamilyAsync(ClinicDbContext db, Guid familyId, DateTime now, CancellationToken ct) =>
        db.RefreshTokens
            .Where(t => t.FamilyId == familyId && t.RevokedUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedUtc, now), ct);

    internal static Guid GetUserId(ClaimsPrincipal principal) =>
        Guid.Parse(principal.FindFirstValue(JwtRegisteredClaimNames.Sub)
            ?? throw new InvalidOperationException("Authenticated user has no 'sub' claim."));
}
