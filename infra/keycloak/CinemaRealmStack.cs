using Pulumi;
using Pulumi.Keycloak;
using Pulumi.Keycloak.Inputs;
using Pulumi.Keycloak.OpenId;
using Pulumi.Keycloak.OpenId.Inputs;
using Provider = Pulumi.Keycloak.Provider;

namespace Cinema.Infra.Keycloak;

/// <summary>
/// Лаб. 09, Ч.3 — realm CinemaRealm як код:
///   realm (реєстрація, скидання пароля, RememberMe, теми) → realm-ролі admin / manager / user / guest
///   → Resource Server-и bookings-api, catalog-api, payments-api (Authorization Services): resource + scopes,
///     role policy на кожну роль, scope permission на кожен scope (Таблиця 7)
///   → clients (фабрика): Postman і Swagger — Authorization Code + PKCE, Aggregator — Client Credentials
///   → тестові користувачі на кожну роль (email підтверджено, тимчасовий пароль, UserRoles).
/// Мікросервіси отримують RPT (grant urn:ietf:params:oauth:grant-type:uma-ticket) з claim authorization.permissions
/// і перевіряють потрібний permission ЛОКАЛЬНО ([RequirePermission]).
/// </summary>
public sealed class CinemaRealmStack : Stack
{
    public const string RealmName = "CinemaRealm";

    public CinemaRealmStack()
    {
        var config = new Pulumi.Config();
        var keycloakUrl = config.Get("keycloakUrl") ?? "http://localhost:8090";
        var temporaryPasswords = config.GetBoolean("temporaryPasswords") ?? true;
        var userPassword = config.RequireSecret("userPassword");

        // ---------- Provider: адмін Keycloak з Aspire (параметр keycloak-password AppHost) ----------
        var provider = new Provider("keycloak", new ProviderArgs
        {
            Url = keycloakUrl,
            ClientId = "admin-cli",
            Username = config.Get("adminUsername") ?? "admin",
            Password = config.RequireSecret("adminPassword"),
            Realm = "master",
            InitialLogin = false,
        });
        var opts = new CustomResourceOptions { Provider = provider };

        // ---------- Realm ----------
        var realm = new Realm("cinema-realm", new RealmArgs
        {
            RealmName = RealmName,
            DisplayName = "Cinema platform",
            Enabled = true,
            RegistrationAllowed = true,
            ResetPasswordAllowed = true,
            RememberMe = true,
            VerifyEmail = false,
            LoginWithEmailAllowed = true,
            LoginTheme = "keycloak",
            AccountTheme = "keycloak.v3",
            AccessTokenLifespan = "15m",
            SsoSessionIdleTimeout = "30m",
        }, opts);
        var realmId = realm.Id;

        // ---------- Realm-ролі ----------
        var roles = Matrix.Roles.ToDictionary(r => r, r => new Role($"role-{r}", new RoleArgs
        {
            RealmId = realmId, Name = r, Description = $"Cinema {r}",
        }, opts));

        // ---------- Resource Server-и: resource + scopes + role policies + scope permissions ----------
        var resourceServers = new Dictionary<string, Client>();
        foreach (var rs in Matrix.ResourceServers)
        {
            var server = ClientFactory.ResourceServer(rs.ClientId, realmId, rs.ClientId, opts);
            resourceServers[rs.ClientId] = server;
            var serverId = server.ResourceServerId;

            var scopes = rs.Scopes.ToDictionary(s => s, s => new ClientAuthorizationScope($"{rs.ClientId}-scope-{s.Replace(':', '-')}",
                new ClientAuthorizationScopeArgs { RealmId = realmId, ResourceServerId = serverId, Name = s }, opts));

            var resource = new ClientAuthorizationResource($"{rs.ClientId}-resource", new ClientAuthorizationResourceArgs
            {
                RealmId = realmId,
                ResourceServerId = serverId,
                Name = rs.ResourceName,
                DisplayName = $"{rs.ResourceName} API",
                Uris = { $"/api/{rs.ResourceName}/*" },
                Scopes = rs.Scopes,
            }, new CustomResourceOptions { Provider = provider, DependsOn = scopes.Values.Cast<Resource>().ToList() });

            // role policy на кожну роль (позитивна логіка)
            var policies = Matrix.Roles.ToDictionary(r => r, r => new ClientRolePolicy($"{rs.ClientId}-policy-{r}", new ClientRolePolicyArgs
            {
                RealmId = realmId,
                ResourceServerId = serverId,
                Name = $"role {r}",
                Type = "role",
                Logic = "POSITIVE",
                DecisionStrategy = "UNANIMOUS",
                Roles = { new ClientRolePolicyRoleArgs { Id = roles[r].Id, Required = true } },
            }, opts));

            // scope permission на КОЖЕН scope: дозволено ролям з матриці (AFFIRMATIVE — достатньо однієї ролі)
            foreach (var scope in rs.Scopes)
            {
                var allowed = Matrix.Roles.Where(r => Matrix.ScopesByRole[r].Contains(scope)).ToArray();
                _ = new ClientAuthorizationPermission($"{rs.ClientId}-perm-{scope.Replace(':', '-')}", new ClientAuthorizationPermissionArgs
                {
                    RealmId = realmId,
                    ResourceServerId = serverId,
                    Name = $"{scope} permission",
                    Description = $"{scope}: {string.Join(", ", allowed)}",
                    Type = "scope",
                    DecisionStrategy = "AFFIRMATIVE",
                    Resources = { resource.Id },
                    Scopes = { scopes[scope].Id },
                    Policies = allowed.Select(r => (Input<string>)policies[r].Id).ToList(),
                }, opts);
            }
        }

        // reviews-api — лише audience (без матриці permissions; відгуки доступні будь-якому автентифікованому)
        var reviewsApi = new Client("reviews-api", new ClientArgs
        {
            RealmId = realmId, ClientId = "reviews-api", Name = "reviews-api", AccessType = "BEARER-ONLY",
        }, opts);

        // ---------- Clients (фабрика + extension-методи) ----------
        string[] audiences = ["bookings-api", "catalog-api", "payments-api", "reviews-api"];
        string[] swaggerRedirects =
        [
            "http://localhost:5080/swagger/oauth2-redirect.html", "http://localhost:5090/swagger/oauth2-redirect.html",
            "http://localhost:5100/swagger/oauth2-redirect.html", "http://localhost:5120/swagger/oauth2-redirect.html"
        ];

        var postman = ClientFactory.AuthorizationCode("cinema-postman", realmId, "cinema-postman",
                ["https://oauth.pstmn.io/v1/callback"], publicClient: false, webOrigins: [], opts)
            .WithAudiences("postman", realmId, audiences, opts).WithRealmRoles("postman", realmId, opts);
        var swagger = ClientFactory.AuthorizationCode("cinema-swagger", realmId, "cinema-swagger",
                swaggerRedirects, publicClient: true, webOrigins: ["+"], opts)
            .WithAudiences("swagger", realmId, audiences, opts).WithRealmRoles("swagger", realmId, opts);
        var aggregator = ClientFactory.ClientCredentials("cinema-aggregator", realmId, "cinema-aggregator", opts)
            .WithAudiences("aggregator", realmId, audiences, opts);
        var tests = ClientFactory.TestRunner("cinema-tests", realmId, "cinema-tests", opts)
            .WithAudiences("tests", realmId, audiences, opts).WithRealmRoles("tests", realmId, opts);

        // ---------- Тестові користувачі: по одному на роль ----------
        var usernames = new List<string>();
        foreach (var (username, first, last, role) in Matrix.Users)
        {
            var user = new User($"user-{username}", new UserArgs
            {
                RealmId = realmId,
                Username = username,
                Email = $"{username}@cinema.local",
                EmailVerified = true,
                FirstName = first,
                LastName = last,
                Enabled = true,
                InitialPassword = new UserInitialPasswordArgs { Value = userPassword, Temporary = temporaryPasswords },
            }, opts);
            _ = new UserRoles($"user-roles-{username}", new UserRolesArgs
            {
                RealmId = realmId, UserId = user.Id, RoleIds = { roles[role].Id }, Exhaustive = false,
            }, opts);
            usernames.Add($"{username} ({role})");
        }

        // ---------- Outputs ----------
        RealmUrl = Output.Create($"{keycloakUrl}/realms/{RealmName}");
        AdminConsoleUrl = Output.Create($"{keycloakUrl}/admin/master/console/#/{RealmName}");
        TokenEndpoint = Output.Create($"{keycloakUrl}/realms/{RealmName}/protocol/openid-connect/token");
        ClientIds = Output.All(postman.ClientId, swagger.ClientId, aggregator.ClientId, tests.ClientId,
            resourceServers["bookings-api"].ClientId, resourceServers["catalog-api"].ClientId,
            resourceServers["payments-api"].ClientId, reviewsApi.ClientId).Apply(ids => (IReadOnlyList<string>)ids.ToList());
        ClientSecrets = Output.Tuple(postman.ClientSecret, aggregator.ClientSecret)
            .Apply(t => (IReadOnlyDictionary<string, string>)new Dictionary<string, string>
            {
                ["cinema-postman"] = t.Item1, ["cinema-aggregator"] = t.Item2
            });
        TestUsers = Output.Create((IReadOnlyList<string>)usernames);
    }

    [Output] public Output<string> RealmUrl { get; set; }
    [Output] public Output<string> AdminConsoleUrl { get; set; }
    [Output] public Output<string> TokenEndpoint { get; set; }
    [Output] public Output<IReadOnlyList<string>> ClientIds { get; set; }
    [Output] public Output<IReadOnlyDictionary<string, string>> ClientSecrets { get; set; }
    [Output] public Output<IReadOnlyList<string>> TestUsers { get; set; }
}
