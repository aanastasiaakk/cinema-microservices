namespace Cinema.Infra.Keycloak;

/// <summary>
/// Таблиці 6–7 методички в домені «Кінотеатр»: Resource Server-и (мікросервіси) з повним набором scopes
/// і які scopes отримує кожна realm-роль. payments-api — ЛИШЕ admin (найчутливіший ресурс).
/// </summary>
public static class Matrix
{
    public static readonly string[] Roles = ["admin", "manager", "user", "guest"];

    public sealed record ResourceServer(string ClientId, string ResourceName, string[] Scopes);

    public static readonly ResourceServer[] ResourceServers =
    [
        new("bookings-api", "bookings", ["bookings:read", "bookings:create", "bookings:update", "bookings:delete", "bookings:approve"]),
        new("catalog-api", "catalog", ["catalog:read", "catalog:create", "catalog:update", "catalog:delete", "catalog:publish"]),
        new("payments-api", "payments", ["payments:read", "payments:process", "payments:refund"]),
    ];

    /// <summary>Роль → scopes на всіх resource server-ах (Таблиця 7).</summary>
    public static readonly Dictionary<string, string[]> ScopesByRole = new()
    {
        ["admin"] = ResourceServers.SelectMany(r => r.Scopes).ToArray(),
        ["manager"] = ["bookings:read", "bookings:update", "bookings:approve", "catalog:read", "catalog:update", "catalog:publish"],
        ["user"] = ["bookings:read", "bookings:create", "catalog:read"],
        ["guest"] = ["catalog:read"],
    };

    /// <summary>Тестові користувачі — по одному на роль.</summary>
    public static readonly (string Username, string FirstName, string LastName, string Role)[] Users =
    [
        ("anna.admin", "Anna", "Admin", "admin"),
        ("max.manager", "Max", "Manager", "manager"),
        ("olena.user", "Olena", "Koval", "user"),
        ("ivan.guest", "Ivan", "Guest", "guest"),
    ];
}
