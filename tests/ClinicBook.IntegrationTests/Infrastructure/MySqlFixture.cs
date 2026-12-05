using MySql.Data.MySqlClient;
using Testcontainers.MySql;

[assembly: AssemblyFixture(typeof(ClinicBook.IntegrationTests.Infrastructure.MySqlFixture))]

namespace ClinicBook.IntegrationTests.Infrastructure;

/// <summary>
/// Starts one real MySQL server in Docker for the whole test run, so integration tests
/// exercise the same database engine as production. Each test app gets its own fresh
/// database on that server, so tests cannot affect each other's data.
/// </summary>
public sealed class MySqlFixture : IAsyncLifetime
{
    private readonly MySqlContainer _container = new MySqlBuilder("mysql:8.4")
        .WithUsername("root") // root may create a separate database per test app
        .Build();

    public string ConnectionString => _container.GetConnectionString();

    /// <summary>Connection string for a brand-new, uniquely named database (created by EF migrations).</summary>
    public string NewDatabaseConnectionString() =>
        new MySqlConnectionStringBuilder(ConnectionString)
        {
            Database = $"clinicbook_{Guid.NewGuid():N}",
        }.ConnectionString;

    public ValueTask InitializeAsync() => new(_container.StartAsync());

    public ValueTask DisposeAsync() => _container.DisposeAsync();
}
