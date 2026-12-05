using System.Net.Http.Json;
using ClinicBook.Api.Features.Auth;
using ClinicBook.Api.Features.Practitioners;
using ClinicBook.Api.Features.Services;

namespace ClinicBook.IntegrationTests.Infrastructure;

internal static class CatalogTestExtensions
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<HttpClient> CreateAdminClientAsync(this ClinicApiFactory factory)
    {
        var client = factory.CreateClient();
        var login = await client.LoginAsync(ClinicApiFactory.AdminEmail, ClinicApiFactory.AdminPassword);
        login.EnsureSuccessStatusCode();
        var tokens = (await login.Content.ReadFromJsonAsync<AuthResponse>(Ct))!;
        return client.WithBearer(tokens.AccessToken);
    }

    public static async Task<ServiceResponse> CreateServiceAsync(
        this HttpClient admin, string? name = null, int durationMinutes = 30, decimal price = 1000m)
    {
        var response = await admin.PostAsJsonAsync("/api/services",
            new ServiceRequest(name ?? $"Service {Guid.NewGuid():N}", null, durationMinutes, price), Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ServiceResponse>(Ct))!;
    }

    /// <summary>Creates a practitioner as admin and returns it with a client signed in as that practitioner.</summary>
    public static async Task<(PractitionerResponse Practitioner, HttpClient Client)> CreatePractitionerAsync(
        this ClinicApiFactory factory, HttpClient admin, params Guid[] serviceIds)
    {
        var email = $"dr-{Guid.NewGuid():N}@clinic.test";
        const string password = "Initial-Password-1";
        var response = await admin.PostAsJsonAsync("/api/practitioners",
            new CreatePractitionerRequest(email, "Dr. Test", password, "Dentist", null, serviceIds), Ct);
        response.EnsureSuccessStatusCode();
        var practitioner = (await response.Content.ReadFromJsonAsync<PractitionerResponse>(Ct))!;

        var client = factory.CreateClient();
        var tokens = await (await client.LoginAsync(email, password)).Content.ReadFromJsonAsync<AuthResponse>(Ct);
        return (practitioner, client.WithBearer(tokens!.AccessToken));
    }
}
