using ClinicBook.Api.Data;
using ClinicBook.Api.Infrastructure.Notifications;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

namespace ClinicBook.IntegrationTests.Infrastructure;

/// <summary>
/// Boots the real ClinicBook.Api in memory against its own fresh MySQL database,
/// with a controllable clock and test-only secrets.
/// </summary>
public sealed class ClinicApiFactory(MySqlFixture mySql, IReadOnlyDictionary<string, string?>? settings = null)
    : WebApplicationFactory<Program>
{
    public const string AdminEmail = "admin@clinicbook.test";
    public const string AdminPassword = "Admin-Password-123";

    // Test-only key; real keys come from secrets / environment variables.
    public const string TestSigningKey = "integration-tests-signing-key-0123456789-abcdef";

    /// <summary>Starts at the real current time; tests move it forward to simulate expiry and lockouts.</summary>
    public FakeTimeProvider Time { get; } = new(DateTimeOffset.UtcNow);

    /// <summary>Emails "sent" by the outbox worker.</summary>
    public RecordingNotificationSender Emails { get; } = new();

    /// <summary>Runs one outbox batch, as the (disabled) background worker would on its next poll.</summary>
    public Task<int> ProcessOutboxAsync() =>
        Services.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(TestContext.Current.CancellationToken);

    /// <summary>Runs a query against this test's database.</summary>
    public async Task<T> QueryDbAsync<T>(Func<ClinicDbContext, Task<T>> query)
    {
        await using var scope = Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<ClinicDbContext>());
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:ClinicDb", mySql.NewDatabaseConnectionString());
        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("Jwt:SigningKey", TestSigningKey);
        builder.UseSetting("SeedAdmin:Email", AdminEmail);
        builder.UseSetting("SeedAdmin:Password", AdminPassword);
        builder.UseSetting("Auth:RateLimitPermitLimit", "10000");

        // Tests drive the outbox explicitly with ProcessOutboxAsync, so results are deterministic.
        builder.UseSetting("Notifications:Enabled", "false");

        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Time);
            services.RemoveAll<INotificationSender>();
            services.AddSingleton<INotificationSender>(Emails);
        });
    }
}
