using System.IdentityModel.Tokens.Jwt;
using Auth.Api.Data;
using Auth.Api.Services;
using Microsoft.Extensions.Options;

namespace Auth.Tests;

public class JwtTokenServiceTests
{
    public const string Secret = "unit-test-secret-key-0123456789abcdef0123456789";
    private static JwtTokenService Create() => new(Options.Create(new JwtSettings { SecretKey = Secret }), TimeProvider.System);
    private static readonly ApplicationUser User = new() { Id = "u-1", UserName = "olena", Email = "olena@example.com" };

    [Fact]
    public void Access_token_has_sub_username_roles_and_15_minutes_lifetime()
    {
        var (token, expires) = Create().GenerateAccessToken(User, ["User", "Admin"]);
        var jwt = new JwtSecurityTokenHandler { MapInboundClaims = false }.ReadJwtToken(token);

        Assert.Equal("u-1", jwt.Subject);
        Assert.Equal("olena", jwt.Claims.Single(c => c.Type == JwtRegisteredClaimNames.UniqueName).Value);
        Assert.Equal(["User", "Admin"], jwt.Claims.Where(c => c.Type == "role").Select(c => c.Value));
        Assert.Equal("cinema-auth", jwt.Issuer);
        Assert.Equal(["cinema-platform"], jwt.Audiences);
        Assert.InRange((expires - DateTime.UtcNow).TotalMinutes, 14.9, 15.1);
        Assert.Equal("HS256", jwt.Header.Alg);
    }

    [Fact]
    public void ValidateToken_accepts_own_token_and_rejects_tampered_or_foreign()
    {
        var service = Create();
        var (token, _) = service.GenerateAccessToken(User, ["User"]);
        Assert.Equal("u-1", service.ValidateToken(token)?.FindFirst("sub")?.Value);

        var parts = token.Split('.');
        var tampered = $"{parts[0]}.{parts[1]}x.{parts[2]}";
        Assert.Null(service.ValidateToken(tampered));

        var foreign = new JwtTokenService(Options.Create(new JwtSettings { SecretKey = Secret + "-other" }), TimeProvider.System);
        Assert.Null(service.ValidateToken(foreign.GenerateAccessToken(User, []).Token));
    }

    [Fact]
    public void Refresh_tokens_are_random_and_stored_as_sha256_hash()
    {
        var service = Create();
        var (a, hashA) = service.GenerateRefreshToken();
        var (b, _) = service.GenerateRefreshToken();

        Assert.NotEqual(a, b);
        Assert.True(a.Length >= 80);
        Assert.Equal(64, hashA.Length);                          // SHA-256 hex
        Assert.Equal(hashA, JwtTokenService.Hash(a));
        Assert.DoesNotContain(a, hashA);
    }
}
