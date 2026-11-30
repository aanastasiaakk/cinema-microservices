using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auth.Tests;

/// <summary>Локальне рішення permission для токенів трьох IdP (PermissionAuthorizationHandler) і вибір схеми за issuer.</summary>
public class PermissionTests
{
    private static async Task<bool> Allowed(ClaimsPrincipal user, string permission)
    {
        var requirement = new PermissionRequirement(permission);
        var context = new AuthorizationHandlerContext([requirement], user, null);
        await new PermissionAuthorizationHandler(NullLogger<PermissionAuthorizationHandler>.Instance).HandleAsync(context);
        return context.HasSucceeded;
    }

    private static ClaimsPrincipal Keycloak(params string[] scopes) => new(new ClaimsIdentity(
    [
        new Claim("sub", "kc-1"),
        new Claim("authorization", JsonSerializer.Serialize(new { permissions = new[] { new { rsname = "bookings", scopes } } }), "JSON")
    ], PlatformAuth.Keycloak));

    [Fact]
    public async Task Keycloak_manager_can_update_and_approve_but_not_delete()
    {
        var manager = Keycloak("bookings:read", "bookings:update", "bookings:approve");
        Assert.True(await Allowed(manager, "bookings:update"));
        Assert.True(await Allowed(manager, "bookings:approve"));
        Assert.False(await Allowed(manager, "bookings:delete"));
        Assert.False(await Allowed(manager, "payments:read"));
    }

    [Fact]
    public async Task IdentityServer_scopes_map_read_and_write_permissions()
    {
        var aggregator = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("client_id", "aggregator_service"), new Claim("scope", "bookings.read"), new Claim("scope", "catalog.read")],
            PlatformAuth.IdentityServer));
        Assert.True(await Allowed(aggregator, "bookings:read"));
        Assert.False(await Allowed(aggregator, "bookings:create"));                 // потрібен bookings.write
        Assert.False(await Allowed(aggregator, "payments:read"));
    }

    [Theory]
    [InlineData("User", "bookings:read", true)]
    [InlineData("User", "bookings:create", true)]
    [InlineData("User", "bookings:delete", false)]
    [InlineData("User", "catalog:update", false)]
    [InlineData("User", "payments:read", false)]
    [InlineData("Admin", "payments:refund", true)]
    [InlineData("Admin", "catalog:delete", true)]
    public async Task AuthService_roles_follow_the_same_matrix(string role, string permission, bool expected)
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "u"), new Claim("role", role)], PlatformAuth.AuthService));
        Assert.Equal(expected, await Allowed(user, permission));
    }

    [Fact]
    public void Matrix_payments_only_for_admin_guest_reads_catalog_only()
    {
        Assert.All(new[] { "manager", "user", "guest" }, r => Assert.DoesNotContain(Permissions.ByRole[r], p => p.StartsWith("payments:")));
        Assert.Equal([Permissions.Catalog.Read], Permissions.ByRole["guest"]);
        Assert.Equal(Permissions.Bookings.All.Length + Permissions.Catalog.All.Length + Permissions.Payments.All.Length, Permissions.ByRole["admin"].Length);
    }

    [Theory]
    [InlineData("cinema-auth", PlatformAuth.AuthService)]
    [InlineData("http://localhost:5200", PlatformAuth.IdentityServer)]
    [InlineData("http://localhost:8090/realms/CinemaRealm", PlatformAuth.Keycloak)]
    public void Scheme_is_selected_by_token_issuer(string issuer, string expected)
    {
        var token = new Microsoft.IdentityModel.JsonWebTokens.JsonWebTokenHandler().CreateToken(
            new Microsoft.IdentityModel.Tokens.SecurityTokenDescriptor { Issuer = issuer, Subject = new ClaimsIdentity([new Claim("sub", "x")]) });
        var context = new DefaultHttpContext { RequestServices = new ServiceProviderStub(new ConfigurationBuilder().Build()) };
        context.Request.Headers.Authorization = "Bearer " + token;
        Assert.Equal(expected, PlatformAuth.SelectScheme(context));
    }

    private sealed class ServiceProviderStub(IConfiguration config) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(IConfiguration) ? config : null;
    }
}
