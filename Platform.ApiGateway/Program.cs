using System.Diagnostics;
using Microsoft.AspNetCore.Authorization;
using Yarp.ReverseProxy.Transforms;
using Yarp.ReverseProxy.Forwarder;
using Yarp.ReverseProxy.Model;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();                                    // Serilog, OpenTelemetry, health, service discovery

// ---------- Лаб. 09: Gateway валідує JWT ПЕРЕД проксіюванням (будь-який з трьох IdP) ----------
// Маршрути /auth/** — anonymous (login, register…); решта — політика "authenticated": без токена → 401 одразу на Gateway.
// Заголовок Authorization YARP передає сервісам далі, і ті валідують токен ще раз незалежно (permissions — у сервісі).
builder.Services.AddAuthentication(PlatformAuth.Scheme)
    .AddPolicyScheme(PlatformAuth.Scheme, "Auth Service / IdentityServer / Keycloak",
        o => o.ForwardDefaultSelector = PlatformAuth.SelectScheme)
    // Ч.1: токени Auth Service
    .AddJwtBearer(PlatformAuth.AuthService, o => PlatformAuth.ConfigureAuthService(o, builder.Configuration))
    // Ч.2: токени IdentityServer — будь-який ApiResource платформи
    .AddJwtBearer(PlatformAuth.IdentityServer, o =>
    {
        o.Authority = builder.Configuration["IdentityServer:Authority"];
        o.TokenValidationParameters.ValidAudiences = ["bookings_api", "catalog_api", "reviews_api", "payments_api"];
        o.RequireHttpsMetadata = false;
        PlatformAuth.ConfigureExternal(o, PlatformAuth.IdentityServer, "role");
    })
    // Ч.3: токени Keycloak (realm CinemaRealm)
    .AddKeycloakJwtBearer(serviceName: "keycloak", realm: PlatformAuth.KeycloakRealm, authenticationScheme: PlatformAuth.Keycloak, o =>
    {
        o.TokenValidationParameters.ValidAudiences = ["bookings-api", "catalog-api", "payments-api", "reviews-api"];
        if (builder.Environment.IsDevelopment()) o.RequireHttpsMetadata = false;
        PlatformAuth.ConfigureExternal(o, PlatformAuth.Keycloak, "roles");
    });
builder.Services.AddAuthorizationBuilder()
    .AddPolicy("authenticated", p => p.RequireAuthenticatedUser());

// YARP: маршрути й кластери — у секції ReverseProxy (appsettings.json); адреси http://<ім'я-ресурсу>
// перетворює на реальні адреси service discovery Aspire.
builder.Services.AddReverseProxy()
    .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"))
    .AddServiceDiscoveryDestinationResolver()
    // варіант А з методички: Gateway додає X-User-Id з перевіреного токена (клієнтський заголовок з такою назвою відкидається)
    .AddTransforms(context => context.AddRequestTransform(transform =>
    {
        transform.ProxyRequest.Headers.Remove("X-User-Id");
        var userId = transform.HttpContext.User.UserId();
        if (!string.IsNullOrEmpty(userId)) transform.ProxyRequest.Headers.TryAddWithoutValidation("X-User-Id", userId);
        return ValueTask.CompletedTask;
    }));

var app = builder.Build();

// 1) CorrelationId: генерується тут, на вході в систему, ДО MapReverseProxy — YARP копіює заголовок у проксований запит
app.UseCorrelationId();

// 2) Логування маршрутизації: метод, шлях, маршрут, кластер, адреса призначення, статус, тривалість, розмір, IP клієнта
app.Use(async (context, next) =>
{
    var sw = Stopwatch.StartNew();
    await next(context);
    sw.Stop();

    var proxy = context.Features.Get<IReverseProxyFeature>();
    var error = context.Features.Get<IForwarderErrorFeature>();
    var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Gateway.Routing");

    if (proxy is null)
    {
        logger.LogDebug("{Method} {Path} handled by gateway itself: {StatusCode} in {ElapsedMs} ms",
            context.Request.Method, context.Request.Path, context.Response.StatusCode, sw.ElapsedMilliseconds);
        return;
    }

    var route = proxy.Route.Config.RouteId;
    var cluster = proxy.Cluster?.Config.ClusterId;
    var destination = proxy.ProxiedDestination?.Model.Config.Address;
    if (error is not null)
        logger.LogWarning(error.Exception,
            "{Method} {Path} -> route {Route} cluster {Cluster} ({Destination}) FAILED: {ForwarderError}, {StatusCode} in {ElapsedMs} ms",
            context.Request.Method, context.Request.Path, route, cluster, destination, error.Error,
            context.Response.StatusCode, sw.ElapsedMilliseconds);
    else
        logger.LogInformation(
            "{Method} {Path} -> route {Route} cluster {Cluster} ({Destination}): {StatusCode} in {ElapsedMs} ms, {ResponseBytes} bytes, client {ClientIp}",
            context.Request.Method, context.Request.Path, route, cluster, destination, context.Response.StatusCode,
            sw.ElapsedMilliseconds, context.Response.ContentLength, context.Connection.RemoteIpAddress?.ToString());
});

// 3) Лаб. 09: автентифікація й авторизація маршрутів (AuthorizationPolicy у ReverseProxy:Routes)
app.UseAuthentication();
app.UseAuthorization();

app.MapReverseProxy();
app.MapDefaultEndpoints();

// довідка: які маршрути обслуговує Gateway
app.MapGet("/", [AllowAnonymous] (IConfiguration config) => Results.Ok(new
{
    gateway = "Cinema API Gateway",
    routes = config.GetSection("ReverseProxy:Routes").GetChildren()
        .Select(r => new { route = r.Key, path = r["Match:Path"], cluster = r["ClusterId"], order = r["Order"], authorization = r["AuthorizationPolicy"] })
}));

app.Run();

public partial class Program;
