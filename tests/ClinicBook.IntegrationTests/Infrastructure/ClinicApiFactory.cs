using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace ClinicBook.IntegrationTests.Infrastructure;

/// <summary>
/// Boots the real ClinicBook.Api in memory, pointed at the test MySQL container.
/// </summary>
public sealed class ClinicApiFactory(MySqlFixture mySql) : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:ClinicDb", mySql.ConnectionString);
    }
}
