using Duende.AccessTokenManagement;

namespace Platform.Aggregator.Security;

/// <summary>
/// Лаб. 09, Ч.2: Aggregator звертається до bookings / catalog / reviews ВІД СВОГО ІМЕНІ — OAuth 2.0 Client Credentials
/// (client aggregator_service в IdentityServer): POST /connect/token з grant_type=client_credentials, client_id і
/// client_secret → access token зі scopes bookings.read catalog.read reviews.read. У токені НЕМАЄ sub (user context),
/// лише ідентичність сервісу. Duende.AccessTokenManagement кешує токен і оновлює його до закінчення терміну.
/// </summary>
public static class ServiceTokens
{
    public const string ClientName = "identityserver.aggregator";
    public const string Scopes = "bookings.read catalog.read reviews.read";

    public static IServiceCollection AddServiceTokens(this IServiceCollection services, IConfiguration config)
    {
        var authority = (config["IdentityServer:Authority"] ?? "http://localhost:5200").TrimEnd('/');
        services.AddClientCredentialsTokenManagement()
            .AddClient(ClientName, client =>
            {
                client.TokenEndpoint = new Uri($"{authority}/connect/token");
                client.ClientId = ClientId.Parse(config["IdentityServer:ClientId"] ?? "aggregator_service");
                client.ClientSecret = ClientSecret.Parse(config["IdentityServer:ClientSecret"] ?? "not-configured");
                client.Scope = Scope.Parse(Scopes);
            });
        return services;
    }

    /// <summary>
    /// Підставляє Bearer-токен Client Credentials у кожен запит цього HttpClient / gRPC-клієнта.
    /// Без секрету клієнта (запуск без Aspire, тести з фейковими сервісами) обробник не додається.
    /// </summary>
    public static IHttpClientBuilder WithServiceToken(this IHttpClientBuilder builder, IConfiguration config) =>
        string.IsNullOrWhiteSpace(config["IdentityServer:ClientSecret"])
            ? builder
            : builder.AddClientCredentialsTokenHandler(ClientCredentialsClientName.Parse(ClientName));
}
