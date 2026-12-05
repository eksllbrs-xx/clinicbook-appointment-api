using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClinicBook.Api.Features.Auth;
using ClinicBook.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace ClinicBook.IntegrationTests;

public sealed class AuthTests(MySqlFixture mySql) : IDisposable
{
    private readonly ClinicApiFactory _factory = new(mySql);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string NewEmail() => $"patient-{Guid.NewGuid():N}@example.com";

    // ---------- registration ----------

    [Fact]
    public async Task Register_creates_a_patient_and_never_returns_the_password_hash()
    {
        var client = _factory.CreateClient();
        var email = NewEmail();

        var response = await client.RegisterAsync(email.ToUpperInvariant(), fullName: "  Maria Santos ");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("password", json, StringComparison.OrdinalIgnoreCase);
        var user = JsonSerializer.Deserialize<UserResponse>(json, JsonSerializerOptions.Web)!;
        Assert.Equal(email, user.Email);          // normalised to lower case
        Assert.Equal("Maria Santos", user.FullName);
        Assert.Equal("Patient", user.Role);       // public sign-up can never create staff
    }

    [Fact]
    public async Task Register_rejects_an_email_that_is_already_taken_regardless_of_case()
    {
        var client = _factory.CreateClient();
        var email = NewEmail();
        await client.RegisterAsync(email);

        var response = await client.RegisterAsync(email.ToUpperInvariant());

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Register_returns_validation_problem_for_bad_input()
    {
        var client = _factory.CreateClient();

        var response = await client.RegisterAsync("not-an-email", password: "short", fullName: "");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>(Ct);
        Assert.NotNull(problem);
        Assert.Contains(problem.Errors.Keys, k => k.Equals("Email", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(problem.Errors.Keys, k => k.Equals("Password", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(problem.Errors.Keys, k => k.Equals("FullName", StringComparison.OrdinalIgnoreCase));
    }

    // ---------- login & access tokens ----------

    [Fact]
    public async Task Login_returns_tokens_and_the_access_token_authorizes_me()
    {
        var client = _factory.CreateClient();
        var email = NewEmail();

        var tokens = await client.SignInAsync(email);
        var me = await client.WithBearer(tokens.AccessToken).GetFromJsonAsync<UserResponse>("/api/auth/me", Ct);

        Assert.Equal("Bearer", tokens.TokenType);
        Assert.False(string.IsNullOrWhiteSpace(tokens.RefreshToken));
        Assert.True(tokens.AccessTokenExpiresUtc < tokens.RefreshTokenExpiresUtc);
        Assert.Equal(email, me!.Email);
    }

    [Fact]
    public async Task Me_without_a_token_returns_401()
    {
        var response = await _factory.CreateClient().GetAsync("/api/auth/me", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_token_signed_with_a_different_key_is_rejected()
    {
        var forged = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "clinicbook-api",
            Audience = "clinicbook-clients",
            Expires = DateTime.UtcNow.AddMinutes(5),
            Claims = new Dictionary<string, object> { ["sub"] = Guid.NewGuid().ToString(), ["role"] = "Admin" },
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey("attacker-controlled-key-0123456789-abcdefgh"u8.ToArray()),
                SecurityAlgorithms.HmacSha256),
        });

        var response = await _factory.CreateClient().WithBearer(forged).GetAsync("/api/users", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Wrong_password_and_unknown_email_get_the_same_generic_401()
    {
        var client = _factory.CreateClient();
        var email = NewEmail();
        await client.RegisterAsync(email);

        var wrongPassword = await client.LoginAsync(email, "Wrong-Password-1");
        var unknownEmail = await client.LoginAsync(NewEmail());

        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknownEmail.StatusCode);
        var a = await wrongPassword.Content.ReadFromJsonAsync<ProblemDetails>(Ct);
        var b = await unknownEmail.Content.ReadFromJsonAsync<ProblemDetails>(Ct);
        Assert.Equal(a!.Detail, b!.Detail); // no hint about which emails exist
    }

    [Fact]
    public async Task Account_locks_after_five_failures_and_unlocks_after_fifteen_minutes()
    {
        var client = _factory.CreateClient();
        var email = NewEmail();
        await client.RegisterAsync(email);

        for (var i = 0; i < 5; i++)
        {
            await client.LoginAsync(email, "Wrong-Password-1");
        }

        // Even the correct password is refused while locked.
        var whileLocked = await client.LoginAsync(email);
        Assert.Equal(HttpStatusCode.Unauthorized, whileLocked.StatusCode);

        _factory.Time.Advance(TimeSpan.FromMinutes(15));

        var afterLockout = await client.LoginAsync(email);
        Assert.Equal(HttpStatusCode.OK, afterLockout.StatusCode);
    }

    // ---------- refresh tokens ----------

    [Fact]
    public async Task Refresh_rotates_the_token_pair()
    {
        var client = _factory.CreateClient();
        var first = await client.SignInAsync(NewEmail());

        var response = await client.RefreshAsync(first.RefreshToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var second = await response.Content.ReadFromJsonAsync<AuthResponse>(Ct);
        Assert.NotEqual(first.RefreshToken, second!.RefreshToken);
        Assert.NotEqual(first.AccessToken, second.AccessToken);
    }

    [Fact]
    public async Task Reusing_a_refresh_token_revokes_the_whole_family()
    {
        var client = _factory.CreateClient();
        var first = await client.SignInAsync(NewEmail());
        var second = (await (await client.RefreshAsync(first.RefreshToken)).Content.ReadFromJsonAsync<AuthResponse>(Ct))!;

        // An attacker replays the old token...
        var replay = await client.RefreshAsync(first.RefreshToken);
        // ...so the legitimate user's newer token is revoked too.
        var legit = await client.RefreshAsync(second.RefreshToken);

        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, legit.StatusCode);
    }

    [Fact]
    public async Task Concurrent_refreshes_with_the_same_token_succeed_only_once()
    {
        var client = _factory.CreateClient();
        var tokens = await client.SignInAsync(NewEmail());

        var responses = await Task.WhenAll(
            Enumerable.Range(0, 5).Select(_ => _factory.CreateClient().RefreshAsync(tokens.RefreshToken)));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(4, responses.Count(r => r.StatusCode == HttpStatusCode.Unauthorized));
    }

    [Fact]
    public async Task Expired_refresh_token_is_rejected()
    {
        var client = _factory.CreateClient();
        var tokens = await client.SignInAsync(NewEmail());

        _factory.Time.Advance(TimeSpan.FromDays(14));

        var response = await client.RefreshAsync(tokens.RefreshToken);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Logout_revokes_the_refresh_token()
    {
        var client = _factory.CreateClient();
        var tokens = await client.SignInAsync(NewEmail());
        client.WithBearer(tokens.AccessToken);

        var logout = await client.PostAsJsonAsync("/api/auth/logout", new RefreshRequest(tokens.RefreshToken), Ct);
        var refresh = await client.RefreshAsync(tokens.RefreshToken);

        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
    }

    // ---------- roles ----------

    [Fact]
    public async Task Users_list_is_forbidden_for_patients_and_allowed_for_the_seeded_admin()
    {
        var patient = await _factory.CreateClient().SignInAsync(NewEmail());
        var patientResponse = await _factory.CreateClient().WithBearer(patient.AccessToken).GetAsync("/api/users", Ct);

        var adminLogin = await _factory.CreateClient().LoginAsync(ClinicApiFactory.AdminEmail, ClinicApiFactory.AdminPassword);
        var admin = (await adminLogin.Content.ReadFromJsonAsync<AuthResponse>(Ct))!;
        var adminResponse = await _factory.CreateClient().WithBearer(admin.AccessToken).GetAsync("/api/users?pageSize=50", Ct);

        Assert.Equal(HttpStatusCode.Forbidden, patientResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, adminResponse.StatusCode);
        var page = await adminResponse.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var roles = page.GetProperty("items").EnumerateArray().Select(u => u.GetProperty("role").GetString()).ToList();
        Assert.Contains("Admin", roles);
        Assert.Contains("Patient", roles);
    }

    public void Dispose() => _factory.Dispose();
}
