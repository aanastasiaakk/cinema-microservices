using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging;

namespace Microsoft.Extensions.Hosting;

/// <summary>
/// Лаб. 09, Ч.3: permissions (scopes Resource Server-ів Keycloak) і матриця ролей — ТЗ для [RequirePermission].
/// Домен «Кінотеатр»: orders-api → bookings-api, products-api → catalog-api, payments-api — демо-сервіс платежів.
/// </summary>
public static class Permissions
{
    public static class Bookings
    {
        public const string Resource = "bookings-api";
        public const string Read = "bookings:read", Create = "bookings:create", Update = "bookings:update",
                            Delete = "bookings:delete", Approve = "bookings:approve";
        public static readonly string[] All = [Read, Create, Update, Delete, Approve];
    }

    public static class Catalog
    {
        public const string Resource = "catalog-api";
        public const string Read = "catalog:read", Create = "catalog:create", Update = "catalog:update",
                            Delete = "catalog:delete", Publish = "catalog:publish";
        public static readonly string[] All = [Read, Create, Update, Delete, Publish];
    }

    public static class Payments
    {
        public const string Resource = "payments-api";
        public const string Read = "payments:read", Process = "payments:process", Refund = "payments:refund";
        public static readonly string[] All = [Read, Process, Refund];
    }

    /// <summary>
    /// Матриця ролей (Таблиця 7). У Keycloak її задають Permission Policies (infra/keycloak), і вона приходить у токені
    /// як authorization.permissions. Для токенів Auth Service (ролі Admin / User) сервіс застосовує ту саму матрицю локально.
    /// payments — ЛИШЕ admin: свідоме рішення, платежі — найчутливіший ресурс.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string[]> ByRole = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
    {
        ["admin"] = [.. Bookings.All, .. Catalog.All, .. Payments.All],
        ["manager"] = [Bookings.Read, Bookings.Update, Bookings.Approve, Catalog.Read, Catalog.Update, Catalog.Publish],
        ["user"] = [Bookings.Read, Bookings.Create, Catalog.Read],
        ["guest"] = [Catalog.Read],
    };

    /// <summary>
    /// Ч.2: OAuth-scope IdentityServer, який покриває permission: читання → "{ресурс}.read", будь-яка зміна → "{ресурс}.write".
    /// </summary>
    public static string ScopeFor(string permission)
    {
        var (resource, action) = (permission[..permission.IndexOf(':')], permission[(permission.IndexOf(':') + 1)..]);
        return action == "read" ? $"{resource}.read" : $"{resource}.write";
    }
}

/// <summary>Вимога: у користувача має бути конкретний permission (наприклад, bookings:delete).</summary>
public sealed class PermissionRequirement(string permission) : IAuthorizationRequirement
{
    public string Permission { get; } = permission;
}

/// <summary>
/// [RequirePermission("bookings:create")] — ім'я політики = permission; політики реєструє Program.cs кожного сервісу
/// (<see cref="PermissionAuthorizationExtensions.AddPermissionPolicies"/>).
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
public sealed class RequirePermissionAttribute(string permission) : AuthorizeAttribute(permission)
{
    public string Permission { get; } = permission;
}

/// <summary>
/// ЛОКАЛЬНЕ рішення «дозволити / заборонити» (без звернення до Identity Provider):
///   1) Keycloak (RPT): claim authorization → permissions[].scopes містить потрібний permission;
///   2) IdentityServer: claim scope містить відповідний OAuth-scope (bookings.write для bookings:create…);
///   3) Auth Service: ролі з токена (Admin / User) → матриця <see cref="Permissions.ByRole"/>.
/// Немає permission → 403 (Forbidden), а не 500.
/// </summary>
public sealed class PermissionAuthorizationHandler(ILogger<PermissionAuthorizationHandler> logger)
    : AuthorizationHandler<PermissionRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        var user = context.User;
        if (user.Identity?.IsAuthenticated != true) return Task.CompletedTask;

        var source = user.Identity.AuthenticationType;
        var granted = source switch
        {
            PlatformAuth.Keycloak => KeycloakPermissions(user).Contains(requirement.Permission),
            PlatformAuth.IdentityServer => Scopes(user).Contains(Permissions.ScopeFor(requirement.Permission)),
            _ => user.FindAll(PlatformAuth.RoleClaim).Any(r =>
                     Permissions.ByRole.TryGetValue(r.Value, out var list) && list.Contains(requirement.Permission))
        };

        if (granted) context.Succeed(requirement);
        else logger.LogWarning("Permission {Permission} denied for {UserId} ({Source})", requirement.Permission,
                               user.UserId() ?? user.FindFirst("client_id")?.Value, source);
        return Task.CompletedTask;
    }

    /// <summary>authorization.permissions[*].scopes з RPT Keycloak (claim authorization — JSON-об'єкт).</summary>
    public static HashSet<string> KeycloakPermissions(ClaimsPrincipal user)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        var json = user.FindFirst("authorization")?.Value;
        if (string.IsNullOrEmpty(json)) return result;
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("permissions", out var permissions)) return result;
        foreach (var p in permissions.EnumerateArray())
            if (p.TryGetProperty("scopes", out var scopes))
                foreach (var s in scopes.EnumerateArray())
                    if (s.GetString() is { } scope) result.Add(scope);
        return result;
    }

    /// <summary>Scopes IdentityServer: окремі claims "scope" або один рядок через пробіл.</summary>
    public static HashSet<string> Scopes(ClaimsPrincipal user) =>
        user.FindAll("scope").SelectMany(c => c.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToHashSet();
}

public static class PermissionAuthorizationExtensions
{
    /// <summary>Політика на КОЖЕН permission сервісу: ім'я політики = permission (для [RequirePermission]).</summary>
    public static AuthorizationBuilder AddPermissionPolicies(this AuthorizationBuilder builder, params string[] permissions)
    {
        foreach (var permission in permissions)
            builder.AddPolicy(permission, p => p.AddRequirements(new PermissionRequirement(permission)));
        return builder;
    }

    /// <summary>Ч.2: scope-based політика для токенів IdentityServer (наприклад, "bookings.read" для gRPC від Aggregator).</summary>
    public static AuthorizationBuilder AddScopePolicies(this AuthorizationBuilder builder, params string[] scopes)
    {
        foreach (var scope in scopes)
            builder.AddPolicy(scope, p => p.RequireAuthenticatedUser().RequireAssertion(ctx =>
                PermissionAuthorizationHandler.Scopes(ctx.User).Contains(scope)));
        return builder;
    }
}
