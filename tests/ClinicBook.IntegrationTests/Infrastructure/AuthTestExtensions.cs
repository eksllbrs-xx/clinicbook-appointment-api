using System.Net.Http.Headers;
using System.Net.Http.Json;
using ClinicBook.Api.Features.Auth;

namespace ClinicBook.IntegrationTests.Infrastructure;

internal static class AuthTestExtensions
{
    public const string DefaultPassword = "Correct-Horse-42";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static Task<HttpResponseMessage> RegisterAsync(
        this HttpClient client, string email, string password = DefaultPassword, string fullName = "Test Patient") =>
        client.PostAsJsonAsync("/api/auth/register", new RegisterRequest(email, password, fullName), Ct);

    public static Task<HttpResponseMessage> LoginAsync(this HttpClient client, string email, string password = DefaultPassword) =>
        client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password), Ct);

    public static Task<HttpResponseMessage> RefreshAsync(this HttpClient client, string refreshToken) =>
        client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(refreshToken), Ct);

    /// <summary>Registers (if needed) and signs in, returning the token pair.</summary>
    public static async Task<AuthResponse> SignInAsync(this HttpClient client, string email, string password = DefaultPassword)
    {
        await client.RegisterAsync(email, password);
        var response = await client.LoginAsync(email, password);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AuthResponse>(Ct))!;
    }

    public static HttpClient WithBearer(this HttpClient client, string accessToken)
    {
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return client;
    }
}
