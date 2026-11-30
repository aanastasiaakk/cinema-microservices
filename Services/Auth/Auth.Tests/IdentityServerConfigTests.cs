extern alias identityserver;
using Duende.IdentityServer.Models;
using Config = identityserver::Platform.IdentityServer.Config;

namespace Auth.Tests;

/// <summary>Ч.2: конфігурація IdentityServer — три clients, ApiResources і ApiScopes.</summary>
public class IdentityServerConfigTests
{
    private static readonly Client[] Clients = Config.Clients("agg-secret", "pm-secret", ["http://localhost:5080/swagger/oauth2-redirect.html"]).ToArray();

    [Fact]
    public void Postman_uses_authorization_code_with_secret_and_offline_access()
    {
        var c = Clients.Single(x => x.ClientId == "postman");
        Assert.Equal(GrantTypes.Code, c.AllowedGrantTypes);
        Assert.True(c.RequireClientSecret);
        Assert.True(c.AllowOfflineAccess);
        Assert.Contains("https://oauth.pstmn.io/v1/callback", c.RedirectUris);
    }

    [Fact]
    public void Aggregator_uses_client_credentials_with_read_scopes_only()
    {
        var c = Clients.Single(x => x.ClientId == "aggregator_service");
        Assert.Equal(GrantTypes.ClientCredentials, c.AllowedGrantTypes);
        Assert.Equal(["bookings.read", "catalog.read", "reviews.read"], c.AllowedScopes.Order());
        Assert.DoesNotContain("openid", c.AllowedScopes);                       // немає user context
    }

    [Fact]
    public void Swagger_is_public_client_with_mandatory_pkce()
    {
        var c = Clients.Single(x => x.ClientId == "swagger");
        Assert.Equal(GrantTypes.Code, c.AllowedGrantTypes);
        Assert.True(c.RequirePkce);
        Assert.False(c.RequireClientSecret);
        Assert.Empty(c.ClientSecrets);
        Assert.Contains("http://localhost:5080", c.AllowedCorsOrigins);
    }

    [Fact]
    public void Every_microservice_is_an_api_resource_with_read_and_write_scopes()
    {
        var resources = Config.ApiResources.ToDictionary(r => r.Name);
        foreach (var (name, prefix) in new[] { ("bookings_api", "bookings"), ("catalog_api", "catalog"), ("reviews_api", "reviews"), ("payments_api", "payments") })
            Assert.Equal([$"{prefix}.read", $"{prefix}.write"], resources[name].Scopes.Order());
        Assert.Contains(Config.IdentityResources, r => r.Name == "openid");
    }
}
