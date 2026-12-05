using ClinicBook.Api.Infrastructure.Auth;
using ClinicBook.Domain.Users;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ClinicBook.Api.Data;

/// <summary>
/// Runs before the server starts listening: applies EF migrations (when enabled) and
/// creates the first administrator from configuration if it does not exist.
/// Public sign-up only ever creates patients, so this is the only way to get an admin.
/// </summary>
public sealed partial class DatabaseInitializer(
    IServiceProvider services,
    IConfiguration configuration,
    TimeProvider time,
    ILogger<DatabaseInitializer> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();

        if (configuration.GetValue<bool>("Database:MigrateOnStartup"))
        {
            await db.Database.MigrateAsync(cancellationToken);
            LogMigrated(logger);
        }

        var seed = scope.ServiceProvider.GetRequiredService<IOptions<SeedAdminOptions>>().Value;
        if (string.IsNullOrWhiteSpace(seed.Email) || string.IsNullOrWhiteSpace(seed.Password))
        {
            return;
        }

        var email = User.NormalizeEmail(seed.Email);
        if (await db.Users.AnyAsync(u => u.Email == email, cancellationToken))
        {
            return;
        }

        var admin = new User(email, seed.FullName, UserRole.Admin, time.GetUtcNow().UtcDateTime);
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>();
        admin.SetPasswordHash(hasher.HashPassword(admin, seed.Password));
        db.Users.Add(admin);
        await db.SaveChangesAsync(cancellationToken);
        LogSeededAdmin(logger, email);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Information, Message = "Database migrations applied")]
    private static partial void LogMigrated(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Seeded administrator account {Email}")]
    private static partial void LogSeededAdmin(ILogger logger, string email);
}
