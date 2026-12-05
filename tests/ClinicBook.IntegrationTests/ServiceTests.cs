using System.Net;
using System.Net.Http.Json;
using ClinicBook.Api.Features.Services;
using ClinicBook.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Http;

namespace ClinicBook.IntegrationTests;

public sealed class ServiceTests(MySqlFixture mySql) : IDisposable
{
    private readonly ClinicApiFactory _factory = new(mySql);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Admin_creates_a_service_and_anyone_can_list_it()
    {
        var admin = await _factory.CreateAdminClientAsync();

        var created = await admin.CreateServiceAsync("Dental cleaning", 45, 1500.50m);
        var list = await _factory.CreateClient().GetFromJsonAsync<List<ServiceResponse>>("/api/services", Ct);

        Assert.Contains(list!, s => s.Id == created.Id && s.DurationMinutes == 45 && s.Price == 1500.50m);
    }

    [Fact]
    public async Task Only_admins_can_create_services()
    {
        var anonymous = await _factory.CreateClient()
            .PostAsJsonAsync("/api/services", new ServiceRequest("X-ray", null, 15, 500m), Ct);
        var patientTokens = await _factory.CreateClient().SignInAsync($"p-{Guid.NewGuid():N}@example.com");
        var patient = await _factory.CreateClient().WithBearer(patientTokens.AccessToken)
            .PostAsJsonAsync("/api/services", new ServiceRequest("X-ray", null, 15, 500m), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, patient.StatusCode);
    }

    [Fact]
    public async Task Duplicate_service_names_are_rejected()
    {
        var admin = await _factory.CreateAdminClientAsync();
        await admin.CreateServiceAsync("Root canal");

        var duplicate = await admin.PostAsJsonAsync("/api/services", new ServiceRequest(" Root canal ", null, 60, 9000m), Ct);

        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
    }

    [Fact]
    public async Task A_duration_off_the_fifteen_minute_grid_is_a_validation_error()
    {
        var admin = await _factory.CreateAdminClientAsync();

        var response = await admin.PostAsJsonAsync("/api/services", new ServiceRequest("Consultation", null, 20, 800m), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>(Ct);
        Assert.True(problem!.Errors.ContainsKey("DurationMinutes"));
    }

    [Fact]
    public async Task Deactivated_services_are_hidden_from_the_public_but_visible_to_admins()
    {
        var admin = await _factory.CreateAdminClientAsync();
        var service = await admin.CreateServiceAsync();

        var update = await admin.PutAsJsonAsync($"/api/services/{service.Id}",
            new ServiceRequest(service.Name, "No longer offered", 30, 1000m, IsActive: false), Ct);
        var publicList = await _factory.CreateClient().GetFromJsonAsync<List<ServiceResponse>>("/api/services?includeInactive=true", Ct);
        var publicGet = await _factory.CreateClient().GetAsync($"/api/services/{service.Id}", Ct);
        var adminList = await admin.GetFromJsonAsync<List<ServiceResponse>>("/api/services?includeInactive=true", Ct);

        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        Assert.DoesNotContain(publicList!, s => s.Id == service.Id);
        Assert.Equal(HttpStatusCode.NotFound, publicGet.StatusCode);
        Assert.Contains(adminList!, s => s.Id == service.Id && !s.IsActive);
    }

    public void Dispose() => _factory.Dispose();
}
