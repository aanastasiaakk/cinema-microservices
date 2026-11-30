using System.Globalization;
using System.Reflection;
using Catalog.Api.Grpc;
using Catalog.Api.IntegrationEvents;
using Catalog.Bll.Events;
using Platform.EventBus;
using Catalog.Api.HealthChecks;
using Catalog.Api.Metrics;
using Catalog.Bll.Interfaces;
using Catalog.Api.Middleware;
using Catalog.Bll;
using Catalog.Dal;
using Catalog.Dal.Interfaces;
using Catalog.Dal.Seeding;
using Microsoft.EntityFrameworkCore;
using Serilog;

// Повідомлення API (валідація, формат чисел) не залежать від локалі машини (uk-UA пише "0,01")
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;

var builder = WebApplication.CreateBuilder(args);

// ---------- Платформа (Лаб. 05): Serilog, OpenTelemetry, health checks, service discovery, CorrelationId ----------
// Рівні логів (у т. ч. SQL-команди EF Core) уточнює секція "Serilog" в appsettings.json.
builder.AddServiceDefaults();

// ---------- EF Core: рядок підключення з appsettings (Aspire перевизначає ConnectionStrings__CinemaCatalog) ----------
var connectionString = builder.Configuration.GetConnectionString("CinemaCatalog")
    ?? throw new InvalidOperationException("Connection string 'CinemaCatalog' is missing");
builder.Services.AddDbContext<CatalogDbContext>(o => o
    .UseSqlServer(connectionString, sql => sql
        .EnableRetryOnFailure(3)
        // свідомо ОДИН запит з JOIN-ами для Include (Eager Loading = 1 SQL-команда в лозі)
        .UseQuerySplittingBehavior(QuerySplittingBehavior.SingleQuery))
    .EnableSensitiveDataLogging(builder.Environment.IsDevelopment()));   // значення параметрів SQL — лише в Development

// ---------- Кешування (Лаб. 06): L1 — пам'ять процесу з обмеженням розміру, L2 — Redis ----------
builder.Services.AddMemoryCache(o =>
{
    o.SizeLimit = 10_000;                                     // ≈ 10 МБ: кожен запис має Size ≈ КБ серіалізованого DTO
    o.CompactionPercentage = 0.25;                            // при переповненні витіснити 25 % (спершу Low/Normal priority)
    o.ExpirationScanFrequency = TimeSpan.FromMinutes(1);
    o.TrackStatistics = true;                                 // для gauge catalog.cache.l1.* (Лаб. 07)
});
if (!string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString("redis")))
    builder.AddRedisDistributedCache("redis",                          // ConnectionStrings:redis від Aspire
        settings => settings.DisableHealthChecks = true,                // власний redis-cache зі статусом Degraded
        o =>
    {
        o.AbortOnConnectFail = false;                         // Redis недоступний → сервіс працює далі (без L2)
        o.ConnectTimeout = 2000;
        o.SyncTimeout = 2000;
        o.AsyncTimeout = 2000;
    });
else
    builder.Services.AddDistributedMemoryCache();             // запуск без Aspire/Redis: L2 у пам'яті процесу

// ---------- gRPC (Лаб. 06): окремий endpoint лише HTTP/2 (див. Kestrel:Endpoints в appsettings.json) ----------
builder.Services.AddGrpc(o =>
{
    o.Interceptors.Add<GrpcLoggingInterceptor>();
    o.EnableDetailedErrors = builder.Environment.IsDevelopment();
});

// ---------- DI: Unit of Work і сервіси — Scoped (один DbContext на запит) ----------
builder.Services.AddScoped<IUnitOfWork, UnitOfWork>();
builder.Services.AddCatalogBll(builder.Configuration["AutoMapper:LicenseKey"]);

// ---------- Лаб. 07: бізнес-метрики (декоратори над BLL) і health checks ----------
builder.Services.AddSingleton<CatalogMetrics>();
builder.Services.Decorate<IMovieService>((inner, sp) => new MeteredMovieService(inner, sp.GetRequiredService<CatalogMetrics>()));
builder.Services.Decorate<IShowtimeService>((inner, sp) => new MeteredShowtimeService(inner, sp.GetRequiredService<CatalogMetrics>()));
builder.Services.AddCatalogHealthChecks(builder.Configuration);

// ---------- Лаб. 09: автентифікація — токени трьох постачальників, кожен валідується ЛОКАЛЬНО ----------
// Схема Platform обирає обробник за issuer токена; без токена → 401, без permission → 403.
builder.Services.AddAuthentication(PlatformAuth.Scheme)
    .AddPolicyScheme(PlatformAuth.Scheme, "Auth Service / IdentityServer / Keycloak",
        o => o.ForwardDefaultSelector = PlatformAuth.SelectScheme)
    // Ч.1: Auth Service (ASP.NET Identity) — той самий issuer, audience і секрет (Jwt:SecretKey), без запиту до Auth Service
    .AddJwtBearer(PlatformAuth.AuthService, o => PlatformAuth.ConfigureAuthService(o, builder.Configuration))
    // Ч.2: Duende IdentityServer — Authority (ключі з /.well-known/openid-configuration) і Audience = ApiResource
    .AddJwtBearer(PlatformAuth.IdentityServer, o =>
    {
        o.Authority = builder.Configuration["IdentityServer:Authority"];
        o.Audience = "catalog_api";
        o.RequireHttpsMetadata = false;
        PlatformAuth.ConfigureExternal(o, PlatformAuth.IdentityServer, "role");
    })
    // Ч.3: Keycloak через Aspire service discovery ("keycloak"), realm CinemaRealm, audience = resource server
    .AddKeycloakJwtBearer(serviceName: "keycloak", realm: PlatformAuth.KeycloakRealm, authenticationScheme: PlatformAuth.Keycloak, o =>
    {
        o.Audience = Permissions.Catalog.Resource;
        if (builder.Environment.IsDevelopment()) o.RequireHttpsMetadata = false;   // Keycloak у розробці — HTTP
        PlatformAuth.ConfigureExternal(o, PlatformAuth.Keycloak, "roles");
    });

// ---------- Авторизація: політика на КОЖЕН permission (Таблиця 9) + scope-політики IdentityServer (gRPC від Aggregator) ----------
builder.Services.AddAuthorizationBuilder()
    .AddPermissionPolicies(Permissions.Catalog.All)
    .AddScopePolicies("catalog.read", "catalog.write");
builder.Services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationHandler, PermissionAuthorizationHandler>();


// ---------- Лаб. 08: шина подій RabbitMQ (Aspire.RabbitMQ.Client, ConnectionStrings:messaging) ----------
builder.AddEventBus();
builder.Services.AddScoped<ICatalogEventPublisher, CatalogIntegrationEventPublisher>();   // замість Null-реалізації BLL

builder.Services.AddControllers();

// ---------- Помилки: ProblemDetails + один глобальний обробник ----------
builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = ctx =>
    ctx.ProblemDetails.Extensions["traceId"] = ctx.HttpContext.TraceIdentifier);
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

// ---------- Swagger ----------
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(o =>
{
    o.SwaggerDoc("v1", new() { Title = "Cinema Catalog API", Version = "v1",
        Description = "Каталог фільмів, жанрів і розкладу (Проєкт №2: EF Core Code First)" });
    var xml = Path.Combine(AppContext.BaseDirectory, $"{Assembly.GetExecutingAssembly().GetName().Name}.xml");
    if (File.Exists(xml)) o.IncludeXmlComments(xml);
    o.AddPlatformSecurity(builder.Configuration, "catalog.read", "catalog.write");
});

var app = builder.Build();

// ---------- Міграції + ідемпотентний сідінг (вимикаються в production через Database:*) ----------
if (app.Configuration.GetValue("Database:MigrateOnStartup", true))
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
    await db.Database.MigrateAsync();                                 // HasData-довідники — у міграції
    if (app.Configuration.GetValue("Database:SeedOnStartup", !app.Environment.IsProduction()))
        await DbInitializer.SeedAsync(db, app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("DbInitializer"));
}

// Порядок: кореляційний Id → лог запиту (бачить фінальний статус) → глобальний обробник помилок
app.UseCorrelationId();
app.UseSerilogRequestLogging(o =>
{
    o.MessageTemplate = "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0} ms";
    o.EnrichDiagnosticContext = (diag, http) =>
    {
        diag.Set("RequestHost", http.Request.Host.Value ?? "");
        diag.Set("UserId", http.User.Identity?.IsAuthenticated == true ? http.User.Identity.Name ?? "" : "anonymous");
    };
});
app.UseExceptionHandler();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(o => o.UseIdentityServerOAuth(app.Configuration));   // Authorization Code + PKCE
}

app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapGrpcService<CatalogGrpcService>();
app.MapGrpcHealthChecksService();
app.MapDefaultEndpoints();
app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();

app.Run();

/// <summary>Для WebApplicationFactory в API-тестах.</summary>
public partial class Program;
