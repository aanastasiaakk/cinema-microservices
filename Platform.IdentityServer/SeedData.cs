using System.Security.Claims;
using Duende.IdentityModel;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Mappers;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Platform.IdentityServer.Data;
using Platform.IdentityServer.Models;

namespace Platform.IdentityServer;

/// <summary>
/// Старт: міграції ТРЬОХ контекстів (PersistedGrantDbContext, ConfigurationDbContext, ApplicationDbContext),
/// перенесення Config у ConfigurationDbContext (клієнти синхронізуються при кожному старті) і тестові користувачі.
/// </summary>
public static class SeedData
{
    public static async Task EnsureSeedDataAsync(WebApplication app)
    {
        using var scope = app.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("SeedData");

        await sp.GetRequiredService<PersistedGrantDbContext>().Database.MigrateAsync();
        var configuration = sp.GetRequiredService<ConfigurationDbContext>();
        await configuration.Database.MigrateAsync();
        await sp.GetRequiredService<ApplicationDbContext>().Database.MigrateAsync();

        var cfg = app.Configuration;
        var clients = Config.Clients(
            cfg["IdentityServer:Clients:AggregatorSecret"] ?? "aggregator_secret",
            cfg["IdentityServer:Clients:PostmanSecret"] ?? "secret",
            cfg.GetSection("IdentityServer:SwaggerRedirectUris").Get<string[]>() ?? []);

        // клієнти — завжди актуальні (секрети й redirect URI могли змінитися); ресурси — лише якщо їх ще немає
        var existing = await configuration.Clients.ToListAsync();
        configuration.Clients.RemoveRange(existing);
        configuration.Clients.AddRange(clients.Select(c => c.ToEntity()));
        if (!await configuration.IdentityResources.AnyAsync())
            configuration.IdentityResources.AddRange(Config.IdentityResources.Select(r => r.ToEntity()));
        if (!await configuration.ApiScopes.AnyAsync())
            configuration.ApiScopes.AddRange(Config.ApiScopes.Select(s => s.ToEntity()));
        if (!await configuration.ApiResources.AnyAsync())
            configuration.ApiResources.AddRange(Config.ApiResources.Select(r => r.ToEntity()));
        await configuration.SaveChangesAsync();
        logger.LogInformation("IdentityServer configuration seeded: {Clients} clients", existing.Count == 0 ? "new" : "refreshed");

        var users = sp.GetRequiredService<UserManager<ApplicationUser>>();
        var password = cfg["IdentityServer:DemoUserPassword"] ?? "Pass123$";
        await EnsureUserAsync(users, "alice", "alice@cinema.local", "Alice Admin", "admin", password, logger);
        await EnsureUserAsync(users, "bob", "bob@cinema.local", "Bob User", "user", password, logger);
    }

    private static async Task EnsureUserAsync(UserManager<ApplicationUser> users, string name, string email, string fullName,
                                              string role, string password, ILogger logger)
    {
        if (await users.FindByNameAsync(name) is not null) return;
        var user = new ApplicationUser { UserName = name, Email = email, EmailConfirmed = true };
        var result = await users.CreateAsync(user, password);
        if (!result.Succeeded) throw new InvalidOperationException(result.Errors.First().Description);
        await users.AddClaimsAsync(user, [new Claim(JwtClaimTypes.Name, fullName), new Claim(JwtClaimTypes.Role, role)]);
        logger.LogInformation("Demo user {User} created", name);
    }
}
