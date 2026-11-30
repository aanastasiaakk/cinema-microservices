using Duende.IdentityServer;
using Duende.IdentityServer.Models;

namespace Platform.IdentityServer;

/// <summary>
/// Ч.2: конфігурація IdentityServer — при першому старті переноситься в ConfigurationDbContext (EF-сховище, SeedData),
/// далі IdentityServer читає її з бази IdentityServerDb.
///   ApiResource на кожен мікросервіс (audience токена) → ApiScope для гранульованих дозволів (read / write);
///   IdentityResources openid, profile, email, roles.
/// </summary>
public static class Config
{
    public static IEnumerable<IdentityResource> IdentityResources =>
    [
        new IdentityResources.OpenId(),
        new IdentityResources.Profile(),
        new IdentityResources.Email(),
        new IdentityResource("roles", "User roles", ["role"])
    ];

    /// <summary>Scopes = окремий дозвіл на кожну дію, а не «все або нічого».</summary>
    public static IEnumerable<ApiScope> ApiScopes =>
    [
        new("bookings.read", "Read bookings"), new("bookings.write", "Create / change bookings"),
        new("catalog.read", "Read catalog"), new("catalog.write", "Manage catalog"),
        new("reviews.read", "Read reviews"), new("reviews.write", "Write reviews"),
        new("payments.read", "Read payments"), new("payments.write", "Process payments")
    ];

    /// <summary>ApiResource = мікросервіс; його ім'я — audience, яку перевіряє AddJwtBearer сервісу.</summary>
    public static IEnumerable<ApiResource> ApiResources =>
    [
        new("bookings_api", "Bookings API") { Scopes = { "bookings.read", "bookings.write" }, UserClaims = { "role", "email" } },
        new("catalog_api", "Catalog API") { Scopes = { "catalog.read", "catalog.write" }, UserClaims = { "role" } },
        new("reviews_api", "Reviews API") { Scopes = { "reviews.read", "reviews.write" }, UserClaims = { "role" } },
        new("payments_api", "Payments API") { Scopes = { "payments.read", "payments.write" }, UserClaims = { "role" } }
    ];

    public static string[] AllApiScopes => ApiScopes.Select(s => s.Name).ToArray();

    /// <param name="aggregatorSecret">Секрет client credentials Aggregator (параметр Aspire aggregator-client-secret).</param>
    /// <param name="postmanSecret">Секрет confidential client Postman.</param>
    /// <param name="swaggerRedirects">Адреси Swagger UI сервісів (…/swagger/oauth2-redirect.html).</param>
    public static IEnumerable<Client> Clients(string aggregatorSecret, string postmanSecret, IReadOnlyList<string> swaggerRedirects) =>
    [
        // Postman — Authorization Code (confidential client) з refresh token (offline_access)
        new Client
        {
            ClientId = "postman",
            ClientName = "Postman (Authorization Code)",
            AllowedGrantTypes = GrantTypes.Code,
            ClientSecrets = { new Secret(postmanSecret.Sha256()) },
            RedirectUris = { "https://oauth.pstmn.io/v1/callback" },
            AllowedScopes = [IdentityServerConstants.StandardScopes.OpenId, IdentityServerConstants.StandardScopes.Profile,
                             IdentityServerConstants.StandardScopes.Email, "roles", .. AllApiScopes],
            AllowOfflineAccess = true,
            AccessTokenLifetime = 900                                    // 15 хв
        },
        // Aggregator — Client Credentials (service-to-service): у токені НЕМАЄ sub, лише client_id і scopes
        new Client
        {
            ClientId = "aggregator_service",
            ClientName = "Platform.Aggregator (Client Credentials)",
            AllowedGrantTypes = GrantTypes.ClientCredentials,
            ClientSecrets = { new Secret(aggregatorSecret.Sha256()) },
            AllowedScopes = { "bookings.read", "catalog.read", "reviews.read" },
            AccessTokenLifetime = 900
        },
        // Swagger UI — PUBLIC client: без секрету, тому обов'язковий PKCE (code_verifier / code_challenge)
        new Client
        {
            ClientId = "swagger",
            ClientName = "Swagger UI (Authorization Code + PKCE)",
            AllowedGrantTypes = GrantTypes.Code,
            RequirePkce = true,
            RequireClientSecret = false,
            RequireConsent = false,
            RedirectUris = [.. swaggerRedirects],
            AllowedCorsOrigins = [.. swaggerRedirects.Select(u => new Uri(u).GetLeftPart(UriPartial.Authority)).Distinct()],
            AllowedScopes = [IdentityServerConstants.StandardScopes.OpenId, IdentityServerConstants.StandardScopes.Profile,
                             "roles", .. AllApiScopes],
            AccessTokenLifetime = 900
        }
    ];
}
