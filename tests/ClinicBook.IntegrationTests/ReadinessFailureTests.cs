using System.Net;
using ClinicBook.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace ClinicBook.IntegrationTests;

public sealed class ReadinessFailureTests
{
    [Fact]
    public async Task Readiness_endpoint_reports_unhealthy_when_database_is_unreachable()
    {
        // Port 1 is never a MySQL server, so the database check must fail quickly.
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            b.UseSetting("ConnectionStrings:ClinicDb",
                "Server=127.0.0.1;Port=1;Database=none;User=none;Password=none;Connection Timeout=2");
            b.UseSetting("Jwt:SigningKey", ClinicApiFactory.TestSigningKey);
        });
        var client = factory.CreateClient();

        var response = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }
}
