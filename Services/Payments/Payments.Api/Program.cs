using Microsoft.AspNetCore.Authorization;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

// ---------- Платформа (Лаб. 05): Serilog, OpenTelemetry, health checks, service discovery, CorrelationId ----------
builder.AddServiceDefaults();

// ---------- Лаб. 09: автентифікація — токени трьох постачальників, валідація ЛОКАЛЬНО (без запиту до IdP) ----------
builder.Services.AddAuthentication(PlatformAuth.Scheme)
    .AddPolicyScheme(PlatformAuth.Scheme, "Auth Service / IdentityServer / Keycloak",
        o => o.ForwardDefaultSelector = PlatformAuth.SelectScheme)
    // Ч.1: Auth Service (ASP.NET Identity) — спільні issuer, audience і секрет
    .AddJwtBearer(PlatformAuth.AuthService, o => PlatformAuth.ConfigureAuthService(o, builder.Configuration))
    // Ч.2: Duende IdentityServer — Authority (ключі з discovery document) і Audience = ApiResource "payments_api"
    .AddJwtBearer(PlatformAuth.IdentityServer, o =>
    {
        o.Authority = builder.Configuration["IdentityServer:Authority"];
        o.Audience = "payments_api";
        o.RequireHttpsMetadata = false;
        PlatformAuth.ConfigureExternal(o, PlatformAuth.IdentityServer, "role");
    })
    // Ч.3: Keycloak (Aspire.Keycloak.Authentication) — realm CinemaRealm, audience = resource server payments-api
    .AddKeycloakJwtBearer(serviceName: "keycloak", realm: PlatformAuth.KeycloakRealm, authenticationScheme: PlatformAuth.Keycloak, o =>
    {
        o.Audience = Permissions.Payments.Resource;
        if (builder.Environment.IsDevelopment()) o.RequireHttpsMetadata = false;   // Keycloak у розробці — HTTP
        PlatformAuth.ConfigureExternal(o, PlatformAuth.Keycloak, "roles");
    });

// ---------- Авторизація: політика на кожен permission з Таблиці 10 + scope-політики IdentityServer ----------
builder.Services.AddAuthorizationBuilder()
    .AddPermissionPolicies(Permissions.Payments.All)                  // payments:read, payments:process, payments:refund
    .AddScopePolicies("payments.read", "payments.write");
builder.Services.AddSingleton<IAuthorizationHandler, PermissionAuthorizationHandler>();

builder.Services.AddControllers();
builder.Services.AddProblemDetails();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(o => o.SwaggerDoc("v1", new() { Title = "Cinema Payments API (demo)", Version = "v1" }));

var app = builder.Build();

app.UseCorrelationId();
app.UseSerilogRequestLogging();
app.UseExceptionHandler();
app.UseStatusCodePages();
if (app.Environment.IsDevelopment())
{
    app.UseSwagger().UseSwaggerUI();
}
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapDefaultEndpoints();

app.Run();

public partial class Program;
