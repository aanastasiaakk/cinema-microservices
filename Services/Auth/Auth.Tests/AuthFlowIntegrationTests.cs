using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Auth.Api.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Auth.Tests;

public sealed class AuthDbFactAttribute : FactAttribute
{
    public static string? ConnectionString => Environment.GetEnvironmentVariable("AUTH_TEST_DB");
    public AuthDbFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(ConnectionString)) Skip = "Set AUTH_TEST_DB to run Auth Service integration tests against SQL Server";
    }
}

/// <summary>Повний сценарій Auth Service на справжньому SQL Server (окрема тестова база, міграції при старті).</summary>
public class AuthFlowIntegrationTests
{
    private static WebApplicationFactory<Program> Factory() => new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
    {
        b.UseEnvironment("Development");
        b.UseSetting("ConnectionStrings:IdentityDb", AuthDbFactAttribute.ConnectionString);
        b.UseSetting("Jwt:SecretKey", JwtTokenServiceTests.Secret);
        b.UseSetting("Auth:Admin:Password", "AdminPassw0rd1");
    });

    private static async Task<(string UserId, string Token)> VerificationMailAsync(string email)
    {
        var mail = DevEmailSender.Sent.First(m => m.To == email && m.Subject.Contains("email"));
        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(new Uri(mail.Link!).Query);
        return await Task.FromResult((query["userId"].ToString(), query["token"].ToString()));
    }

    [AuthDbFact]
    public async Task Register_verify_login_refresh_rotation_and_reuse_detection()
    {
        using var factory = Factory();
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        var name = "it" + Guid.NewGuid().ToString("N")[..8];
        var email = name + "@example.com";

        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/auth/register", new { username = name, email, password = "Passw0rd1" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/auth/login", new { login = name, password = "Passw0rd1" })).StatusCode);

        var (userId, token) = await VerificationMailAsync(email);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/auth/verify-email", new { userId, token })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/auth/verify-email", new { userId, token })).StatusCode);   // одноразовий

        var login = await client.PostAsJsonAsync("/auth/login", new { login = name, password = "Passw0rd1" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var cookie = login.Headers.GetValues("Set-Cookie").Single();
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        var firstRefresh = cookie.Split(';')[0].Split('=', 2)[1];
        var body = await login.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["User"], body.GetProperty("roles").EnumerateArray().Select(r => r.GetString()));

        var refreshed = await client.PostAsync("/auth/refresh-token", null);                  // cookie з HandleCookies
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);

        // повторне використання вже ротованого токена → 401 і відкликання всіх активних токенів
        var reuse = await factory.CreateClient().PostAsJsonAsync("/auth/refresh-token", new { refreshToken = firstRefresh });
        Assert.Equal(HttpStatusCode.Unauthorized, reuse.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/auth/refresh-token", null)).StatusCode);

        // User не має доступу до admin-ендпоінтів, але бачить власний профіль
        var access = body.GetProperty("accessToken").GetString();
        var api = factory.CreateClient();
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", access);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.GetAsync("/users")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync($"/users/{userId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.GetAsync("/users/some-other-user")).StatusCode);
    }

    [AuthDbFact]
    public async Task Admin_is_seeded_with_roles_and_manages_users()
    {
        using var factory = Factory();
        var client = factory.CreateClient();
        var login = await client.PostAsJsonAsync("/auth/login", new { login = "admin", password = "AdminPassw0rd1" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var body = await login.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("Admin", body.GetProperty("roles").EnumerateArray().Select(r => r.GetString()));

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.GetProperty("accessToken").GetString());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/users")).StatusCode);
    }
}
