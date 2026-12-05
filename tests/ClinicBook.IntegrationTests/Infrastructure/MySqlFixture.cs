using Testcontainers.MySql;

[assembly: AssemblyFixture(typeof(ClinicBook.IntegrationTests.Infrastructure.MySqlFixture))]

namespace ClinicBook.IntegrationTests.Infrastructure;

/// <summary>
/// Starts one real MySQL server in Docker for the whole test run (shared by all tests),
/// so integration tests exercise the same database engine as production.
/// </summary>
public sealed class MySqlFixture : IAsyncLifetime
{
    private readonly MySqlContainer _container = new MySqlBuilder("mysql:8.4")
        .WithDatabase("clinicbook_tests")
        .Build();

    public string ConnectionString => _container.GetConnectionString();

    public ValueTask InitializeAsync() => new(_container.StartAsync());

    public ValueTask DisposeAsync() => _container.DisposeAsync();
}
