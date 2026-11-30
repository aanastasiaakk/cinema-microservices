using Auth.Api.Data;
using Microsoft.AspNetCore.Identity;

namespace Auth.Api.Services;

/// <summary>Ролі платформи (створюються при старті) і перший адміністратор з конфігурації Auth:Admin.</summary>
public static class Roles
{
    public const string User = "User";
    public const string Admin = "Admin";
    public static readonly string[] All = [User, Admin];
}

public static class IdentitySeeder
{
    public static async Task SeedAsync(IServiceProvider services, IConfiguration config, ILogger logger)
    {
        var roles = services.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var role in Roles.All)
            if (!await roles.RoleExistsAsync(role))
            {
                await roles.CreateAsync(new IdentityRole(role));
                logger.LogInformation("Role {Role} created", role);
            }

        var email = config["Auth:Admin:Email"];
        var password = config["Auth:Admin:Password"];
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password)) return;

        var users = services.GetRequiredService<UserManager<ApplicationUser>>();
        if (await users.FindByEmailAsync(email) is not null) return;
        var admin = new ApplicationUser { UserName = "admin", Email = email, EmailConfirmed = true, DisplayName = "Administrator" };
        var result = await users.CreateAsync(admin, password);
        if (!result.Succeeded)
        {
            logger.LogError("Admin seed failed: {Errors}", string.Join("; ", result.Errors.Select(e => e.Description)));
            return;
        }
        await users.AddToRolesAsync(admin, Roles.All);
        logger.LogInformation("Admin user {Email} created", email);
    }
}
