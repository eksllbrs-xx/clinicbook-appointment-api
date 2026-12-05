using System.Globalization;
using System.Threading.RateLimiting;
using ClinicBook.Domain.Users;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace ClinicBook.Api.Infrastructure.Auth;

public static class AuthServiceCollectionExtensions
{
    public const string AuthRateLimitPolicy = "auth";
    public const string AdminOnlyPolicy = "AdminOnly";
    public const string StaffPolicy = "Staff";
    public const string PatientOnlyPolicy = "PatientOnly";

    public static IServiceCollection AddClinicAuth(this IServiceCollection services)
    {
        // Options are validated when the app starts, so a missing or weak key fails fast.
        services.AddOptions<JwtOptions>()
            .BindConfiguration(JwtOptions.SectionName)
            .ValidateDataAnnotations()
            .Validate(o => o.HasStrongSigningKey, "Jwt:SigningKey must be at least 32 bytes.")
            .ValidateOnStart();
        services.AddOptions<AuthOptions>()
            .BindConfiguration(AuthOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<SeedAdminOptions>().BindConfiguration(SeedAdminOptions.SectionName);

        services.AddSingleton<TokenService>();
        services.AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>();

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<JwtOptions>>((bearer, jwt) =>
            {
                bearer.MapInboundClaims = false; // keep "sub", "role", "name" as issued
                bearer.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = jwt.Value.Issuer,
                    ValidAudience = jwt.Value.Audience,
                    IssuerSigningKey = TokenService.CreateSigningKey(jwt.Value.SigningKey),
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                    NameClaimType = TokenService.NameClaim,
                    RoleClaimType = TokenService.RoleClaim,
                    ClockSkew = TimeSpan.FromSeconds(30),
                };
            });

        services.AddAuthorizationBuilder()
            .AddPolicy(AdminOnlyPolicy, p => p.RequireRole(nameof(UserRole.Admin)))
            .AddPolicy(StaffPolicy, p => p.RequireRole(nameof(UserRole.Admin), nameof(UserRole.Practitioner)))
            .AddPolicy(PatientOnlyPolicy, p => p.RequireRole(nameof(UserRole.Patient)));

        services.AddRateLimiter(limiter =>
        {
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            limiter.AddPolicy(AuthRateLimitPolicy, http =>
            {
                var auth = http.RequestServices.GetRequiredService<IOptions<AuthOptions>>().Value;
                return RateLimitPartition.GetFixedWindowLimiter(
                    http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = auth.RateLimitPermitLimit,
                        Window = TimeSpan.FromSeconds(auth.RateLimitWindowSeconds),
                        QueueLimit = 0,
                    });
            });
            limiter.OnRejected = async (context, token) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter =
                        ((int)retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
                }

                await TypedResults.Problem(
                        statusCode: StatusCodes.Status429TooManyRequests,
                        title: "Too many requests",
                        detail: "Too many authentication attempts. Please wait and try again.")
                    .ExecuteAsync(context.HttpContext);
            };
        });

        return services;
    }
}
