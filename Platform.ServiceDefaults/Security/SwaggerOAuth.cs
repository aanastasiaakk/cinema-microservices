using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;
using Swashbuckle.AspNetCore.SwaggerUI;

namespace Microsoft.Extensions.Hosting;

/// <summary>
/// Лаб. 09, Ч.2: кнопка «Authorize» у Swagger UI сервісів — public client "swagger" IdentityServer
/// (Authorization Code + PKCE, без секрету) і запасний варіант «вставити Bearer-токен» (Auth Service / Keycloak).
/// </summary>
public static class SwaggerOAuth
{
    public static void AddPlatformSecurity(this SwaggerGenOptions options, IConfiguration config, params string[] scopes)
    {
        var authority = (config["IdentityServer:Authority"] ?? "http://localhost:5200").TrimEnd('/');
        options.AddSecurityDefinition("oauth2", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.OAuth2,
            Description = "IdentityServer: Authorization Code + PKCE (client swagger)",
            Flows = new OpenApiOAuthFlows
            {
                AuthorizationCode = new OpenApiOAuthFlow
                {
                    AuthorizationUrl = new Uri($"{authority}/connect/authorize"),
                    TokenUrl = new Uri($"{authority}/connect/token"),
                    Scopes = scopes.Prepend("openid").Prepend("profile").ToDictionary(s => s, s => s)
                }
            }
        });
        options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT",
            Description = "Access token Auth Service (POST /auth/login) або Keycloak"
        });
        options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference("oauth2", document)] = [.. scopes],
            [new OpenApiSecuritySchemeReference("Bearer", document)] = []
        });
    }

    public static void UseIdentityServerOAuth(this SwaggerUIOptions options, IConfiguration config)
    {
        options.OAuthClientId("swagger");
        options.OAuthUsePkce();                                          // public client → PKCE обов'язковий
        options.OAuthAppName("Cinema platform");
    }
}
