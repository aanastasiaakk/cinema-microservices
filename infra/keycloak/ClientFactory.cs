using Pulumi;
using Pulumi.Keycloak.OpenId;
using Pulumi.Keycloak.OpenId.Inputs;

namespace Cinema.Infra.Keycloak;

/// <summary>
/// Factory pattern для clients: однакові налаштування кожного типу клієнта в одному місці.
///   AuthorizationCode — користувач логіниться в браузері (Postman, Swagger), PKCE S256;
///   ClientCredentials — сервіс-до-сервісу (Aggregator), без user context;
///   ResourceServer   — мікросервіс з увімкненими Authorization Services (resources, scopes, policies, permissions).
/// </summary>
public static class ClientFactory
{
    public static Client AuthorizationCode(string name, Input<string> realmId, string clientId, string[] redirectUris,
                                           bool publicClient, string[] webOrigins, CustomResourceOptions options) =>
        new(name, new ClientArgs
        {
            RealmId = realmId,
            ClientId = clientId,
            Name = clientId,
            AccessType = publicClient ? "PUBLIC" : "CONFIDENTIAL",
            StandardFlowEnabled = true,                                   // Authorization Code
            ImplicitFlowEnabled = false,
            DirectAccessGrantsEnabled = false,
            PkceCodeChallengeMethod = "S256",                             // PKCE (обов'язковий для public client)
            ValidRedirectUris = redirectUris,
            WebOrigins = webOrigins,
            FullScopeAllowed = true,
        }, options);

    public static Client ClientCredentials(string name, Input<string> realmId, string clientId, CustomResourceOptions options) =>
        new(name, new ClientArgs
        {
            RealmId = realmId,
            ClientId = clientId,
            Name = clientId,
            AccessType = "CONFIDENTIAL",
            ServiceAccountsEnabled = true,                                // Client Credentials Flow
            StandardFlowEnabled = false,
            DirectAccessGrantsEnabled = false,
        }, options);

    /// <summary>Лише для автоматизованої перевірки матриці (Direct Access Grants) — у production не створюється.</summary>
    public static Client TestRunner(string name, Input<string> realmId, string clientId, CustomResourceOptions options) =>
        new(name, new ClientArgs
        {
            RealmId = realmId,
            ClientId = clientId,
            Name = clientId + " (dev only)",
            AccessType = "PUBLIC",
            DirectAccessGrantsEnabled = true,
            StandardFlowEnabled = false,
        }, options);

    public static Client ResourceServer(string name, Input<string> realmId, string clientId, CustomResourceOptions options) =>
        new(name, new ClientArgs
        {
            RealmId = realmId,
            ClientId = clientId,
            Name = clientId,
            AccessType = "CONFIDENTIAL",
            ServiceAccountsEnabled = true,                                // вимога Keycloak для Authorization Services
            StandardFlowEnabled = false,
            Authorization = new ClientAuthorizationArgs
            {
                PolicyEnforcementMode = "ENFORCING",
                DecisionStrategy = "AFFIRMATIVE",                         // permission → дозволено, якщо дозволяє хоч одна політика
                KeepDefaults = false,
                AllowRemoteResourceManagement = false,
            },
        }, options);
}

/// <summary>Extension-методи: default scopes / audience / ролі в токені — винесено, щоб не дублювати для кожного клієнта.</summary>
public static class ClientExtensions
{
    /// <summary>aud у токені = resource server-и: мікросервіси перевіряють Audience (bookings-api, catalog-api…).</summary>
    public static Client WithAudiences(this Client client, string prefix, Input<string> realmId, IEnumerable<string> audiences,
                                       CustomResourceOptions options)
    {
        foreach (var audience in audiences)
            _ = new AudienceProtocolMapper($"{prefix}-aud-{audience}", new AudienceProtocolMapperArgs
            {
                RealmId = realmId,
                ClientId = client.Id,
                Name = $"audience {audience}",
                IncludedCustomAudience = audience,
                AddToAccessToken = true,
                AddToIdToken = false,
            }, options);
        return client;
    }

    /// <summary>Realm-ролі в claim "roles" (масив) — сервіс бачить роль, а permissions бере з authorization.permissions.</summary>
    public static Client WithRealmRoles(this Client client, string prefix, Input<string> realmId, CustomResourceOptions options)
    {
        _ = new UserRealmRoleProtocolMapper($"{prefix}-roles", new UserRealmRoleProtocolMapperArgs
        {
            RealmId = realmId,
            ClientId = client.Id,
            Name = "realm roles",
            ClaimName = "roles",
            Multivalued = true,
            AddToAccessToken = true,
            AddToIdToken = true,
            AddToUserinfo = true,
        }, options);
        return client;
    }
}
