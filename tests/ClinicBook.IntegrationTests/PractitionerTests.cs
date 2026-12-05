using System.Net;
using System.Net.Http.Json;
using ClinicBook.Api.Features.Auth;
using ClinicBook.Api.Features.Practitioners;
using ClinicBook.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Http;

namespace ClinicBook.IntegrationTests;

public sealed class PractitionerTests(MySqlFixture mySql) : IDisposable
{
    private readonly ClinicApiFactory _factory = new(mySql);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Admin_creates_a_practitioner_who_can_sign_in_with_the_practitioner_role()
    {
        var admin = await _factory.CreateAdminClientAsync();
        var cleaning = await admin.CreateServiceAsync("Cleaning");

        var (practitioner, client) = await _factory.CreatePractitionerAsync(admin, cleaning.Id);
        var me = await client.GetFromJsonAsync<UserResponse>("/api/auth/me", Ct);

        Assert.Equal("Dr. Test", practitioner.FullName);
        Assert.Equal("Cleaning", Assert.Single(practitioner.Services).Name);
        Assert.Equal("Practitioner", me!.Role);
        Assert.Equal(practitioner.UserId, me.Id);
    }

    [Fact]
    public async Task Creating_a_practitioner_with_an_unknown_service_fails_without_creating_the_account()
    {
        var admin = await _factory.CreateAdminClientAsync();
        var email = $"dr-{Guid.NewGuid():N}@clinic.test";

        var response = await admin.PostAsJsonAsync("/api/practitioners",
            new CreatePractitionerRequest(email, "Dr. Ghost", "Initial-Password-1", "Dentist", null, [Guid.NewGuid()]), Ct);
        var login = await _factory.CreateClient().LoginAsync(email, "Initial-Password-1");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
    }

    [Fact]
    public async Task Practitioners_can_be_filtered_by_service()
    {
        var admin = await _factory.CreateAdminClientAsync();
        var whitening = await admin.CreateServiceAsync();
        var braces = await admin.CreateServiceAsync();
        var (a, _) = await _factory.CreatePractitionerAsync(admin, whitening.Id);
        var (b, _) = await _factory.CreatePractitionerAsync(admin, braces.Id);

        var list = await _factory.CreateClient()
            .GetFromJsonAsync<List<PractitionerResponse>>($"/api/practitioners?serviceId={whitening.Id}", Ct);

        Assert.Contains(list!, p => p.Id == a.Id);
        Assert.DoesNotContain(list!, p => p.Id == b.Id);
    }

    [Fact]
    public async Task Admin_replaces_the_services_a_practitioner_offers()
    {
        var admin = await _factory.CreateAdminClientAsync();
        var first = await admin.CreateServiceAsync();
        var second = await admin.CreateServiceAsync();
        var (p, _) = await _factory.CreatePractitionerAsync(admin, first.Id);

        var response = await admin.PutAsJsonAsync($"/api/practitioners/{p.Id}/services",
            new SetServicesRequest([second.Id]), Ct);
        var updated = await response.Content.ReadFromJsonAsync<PractitionerResponse>(Ct);

        Assert.Equal(second.Id, Assert.Single(updated!.Services).Id);
    }

    [Fact]
    public async Task Patients_cannot_create_practitioners()
    {
        var patient = await _factory.CreateClient().SignInAsync($"p-{Guid.NewGuid():N}@example.com");

        var response = await _factory.CreateClient().WithBearer(patient.AccessToken).PostAsJsonAsync("/api/practitioners",
            new CreatePractitionerRequest("x@clinic.test", "Mallory", "Initial-Password-1", "Dentist", null, null), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Practitioner_email_must_be_unique_across_all_accounts()
    {
        var admin = await _factory.CreateAdminClientAsync();

        var response = await admin.PostAsJsonAsync("/api/practitioners",
            new CreatePractitionerRequest(ClinicApiFactory.AdminEmail, "Dup", "Initial-Password-1", "Dentist", null, null), Ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    public void Dispose() => _factory.Dispose();
}
