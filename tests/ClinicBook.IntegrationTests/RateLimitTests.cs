using System.Net;
using ClinicBook.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using System.Net.Http.Json;

namespace ClinicBook.IntegrationTests;

public sealed class RateLimitTests(MySqlFixture mySql)
{
    [Fact]
    public async Task Auth_endpoints_return_429_with_problem_details_after_the_limit()
    {
        await using var factory = new ClinicApiFactory(mySql, new Dictionary<string, string?>
        {
            ["Auth:RateLimitPermitLimit"] = "3",
        });
        var client = factory.CreateClient();

        for (var i = 0; i < 3; i++)
        {
            var allowed = await client.LoginAsync("someone@example.com", "Wrong-Password-1");
            Assert.Equal(HttpStatusCode.Unauthorized, allowed.StatusCode);
        }

        var blocked = await client.LoginAsync("someone@example.com", "Wrong-Password-1");

        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        var problem = await blocked.Content.ReadFromJsonAsync<ProblemDetails>(TestContext.Current.CancellationToken);
        Assert.Equal(429, problem?.Status);
    }
}
