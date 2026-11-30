using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Microsoft.Extensions.Hosting;

/// <summary>
/// Лаб. 09: платформа приймає access-токени ТРЬОХ постачальників ідентичності; кожен сервіс валідує їх
/// ЛОКАЛЬНО (підпис, issuer, audience, lifetime), без запиту до Identity Provider на кожен виклик:
///   • AuthService     — власний Auth Service на ASP.NET Identity (Ч.1), HMAC-SHA256 спільним ключем Jwt:SecretKey;
///   • IdentityServer  — Duende IdentityServer (Ч.2), RSA-ключі з discovery document (Authority);
///   • Keycloak        — realm CinemaRealm (Ч.3), ключі з OIDC discovery realm.
/// Схема за замовчуванням <see cref="Scheme"/> — policy scheme: читає issuer НЕВАЛІДОВАНОГО токена лише для вибору
/// схеми, а повну перевірку виконує обрана схема.
/// </summary>
public static class PlatformAuth
{
    public const string Scheme = "Platform";
    public const string AuthService = "AuthService";
    public const string IdentityServer = "IdentityServer";
    public const string Keycloak = "Keycloak";

    /// <summary>Realm Keycloak, який створює Pulumi (infra/keycloak).</summary>
    public const string KeycloakRealm = "CinemaRealm";

    /// <summary>Claim з ролями: "role" (Auth Service, IdentityServer), "roles" (Keycloak, mapper realm roles).</summary>
    public const string RoleClaim = "role";

    public static string SelectScheme(HttpContext context)
    {
        var header = context.Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return AuthService;
        var raw = header["Bearer ".Length..].Trim();
        var handler = new JsonWebTokenHandler();
        if (!handler.CanReadToken(raw)) return AuthService;
        var issuer = handler.ReadJsonWebToken(raw).Issuer ?? "";
        if (issuer.Contains("/realms/", StringComparison.Ordinal)) return Keycloak;
        var config = context.RequestServices.GetService(typeof(IConfiguration)) as IConfiguration;
        return string.Equals(issuer, config?["Jwt:Issuer"] ?? JwtDefaults.Issuer, StringComparison.Ordinal)
            ? AuthService : IdentityServer;
    }

    /// <summary>Параметри валідації токенів Auth Service (Ч.1): той самий issuer / audience / секрет, що й у видавця.</summary>
    public static void ConfigureAuthService(JwtBearerOptions options, IConfiguration config)
    {
        var secret = config["Jwt:SecretKey"];
        options.MapInboundClaims = false;                                // claims як у токені: sub, unique_name, role
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = config["Jwt:Issuer"] ?? JwtDefaults.Issuer,
            ValidAudience = config["Jwt:Audience"] ?? JwtDefaults.Audience,
            IssuerSigningKey = string.IsNullOrEmpty(secret) ? null : new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret)),
            ValidateIssuer = true, ValidateAudience = true, ValidateLifetime = true, ValidateIssuerSigningKey = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            NameClaimType = JwtRegisteredClaimNames.UniqueName,
            RoleClaimType = RoleClaim,
            AuthenticationType = AuthService
        };
    }

    /// <summary>Спільне для IdentityServer і Keycloak: claims без перейменування, тип автентифікації = назва схеми.</summary>
    public static void ConfigureExternal(JwtBearerOptions options, string scheme, string roleClaim)
    {
        options.MapInboundClaims = false;
        options.TokenValidationParameters.NameClaimType = scheme == Keycloak ? "preferred_username" : "name";
        options.TokenValidationParameters.RoleClaimType = roleClaim;
        options.TokenValidationParameters.AuthenticationType = scheme;
        options.TokenValidationParameters.ClockSkew = TimeSpan.FromSeconds(30);
    }

    /// <summary>Ідентифікатор користувача з токена будь-якого постачальника (sub).</summary>
    public static string? UserId(this ClaimsPrincipal user) => user.FindFirst(JwtRegisteredClaimNames.Sub)?.Value;

    public static string? Email(this ClaimsPrincipal user) => user.FindFirst(JwtRegisteredClaimNames.Email)?.Value;

    /// <summary>Ролі з токена будь-якого IdP: "role" (Auth Service, IdentityServer), "roles" і realm_access.roles (Keycloak).</summary>
    public static IReadOnlyCollection<string> Roles(this ClaimsPrincipal user)
    {
        var roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var claim in user.FindAll(RoleClaim).Concat(user.FindAll("roles"))) roles.Add(claim.Value);
        var realmAccess = user.FindFirst("realm_access")?.Value;
        if (!string.IsNullOrEmpty(realmAccess))
        {
            using var doc = System.Text.Json.JsonDocument.Parse(realmAccess);
            if (doc.RootElement.TryGetProperty("roles", out var list))
                foreach (var r in list.EnumerateArray())
                    if (r.GetString() is { } role) roles.Add(role);
        }
        return roles;
    }
}

/// <summary>Значення за замовчуванням для Auth Service (перевизначаються секцією Jwt).</summary>
public static class JwtDefaults
{
    public const string Issuer = "cinema-auth";
    public const string Audience = "cinema-platform";
}
