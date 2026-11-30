extern alias payments;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Auth.Api.Data;
using Auth.Api.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Options;
using PaymentsProgram = payments::Program;

namespace Auth.Tests;

/// <summary>
/// Повний конвеєр payments-api зі справжніми JWT Auth Service (HMAC): без токена → 401, User → 403 (платежі лише admin),
/// Admin → 200; підроблений підпис → 401. Сервіс НЕ звертається до Auth Service — валідація локальна.
/// </summary>
public class PaymentsAuthorizationTests : IClassFixture<WebApplicationFactory<PaymentsProgram>>
{
    private readonly HttpClient _client;
    private readonly JwtTokenService _tokens = new(Options.Create(new JwtSettings { SecretKey = JwtTokenServiceTests.Secret }), TimeProvider.System);

    public PaymentsAuthorizationTests(WebApplicationFactory<PaymentsProgram> factory) =>
        _client = factory.WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Development");
            b.UseSetting("Jwt:SecretKey", JwtTokenServiceTests.Secret);
        }).CreateClient();

    private HttpRequestMessage Get(string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/payments");
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    private string Token(params string[] roles) =>
        _tokens.GenerateAccessToken(new ApplicationUser { Id = "u-" + string.Join("-", roles), UserName = "t", Email = "t@example.com" }, roles).Token;

    [Fact]
    public async Task Without_token_returns_401()
        => Assert.Equal(HttpStatusCode.Unauthorized, (await _client.SendAsync(Get(null))).StatusCode);

    [Fact]
    public async Task User_role_gets_403_admin_gets_200()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(Get(Token("User")))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(Get(Token("User", "Admin")))).StatusCode);
    }

    [Fact]
    public async Task Token_signed_with_another_key_returns_401()
    {
        var foreign = new JwtTokenService(Options.Create(new JwtSettings { SecretKey = JwtTokenServiceTests.Secret + "-evil" }), TimeProvider.System);
        var token = foreign.GenerateAccessToken(new ApplicationUser { Id = "x", UserName = "x", Email = "x@x.x" }, ["Admin"]).Token;
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.SendAsync(Get(token))).StatusCode);
    }

    [Fact]
    public async Task Admin_can_process_and_refund()
    {
        var admin = Token("Admin");
        var process = new HttpRequestMessage(HttpMethod.Post, "/api/payments/process") { Content = JsonContent.Create(new { bookingId = 1, amount = 100 }) };
        process.Headers.Authorization = new AuthenticationHeaderValue("Bearer", admin);
        var response = await _client.SendAsync(process);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var payment = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();

        var refund = new HttpRequestMessage(HttpMethod.Post, "/api/payments/refund") { Content = JsonContent.Create(new { paymentId = payment.GetProperty("id").GetGuid() }) };
        refund.Headers.Authorization = new AuthenticationHeaderValue("Bearer", admin);
        Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(refund)).StatusCode);
    }
}
