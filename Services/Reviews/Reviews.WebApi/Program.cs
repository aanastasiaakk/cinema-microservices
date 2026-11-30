using System.Globalization;
using System.Reflection;
using MongoDB.Driver;
using Reviews.Application;
using Reviews.Infrastructure;
using Reviews.WebApi.Contracts;
using Reviews.WebApi.Grpc;
using Reviews.WebApi.HealthChecks;
using Reviews.WebApi.IntegrationEvents;
using Platform.EventBus;
using Reviews.WebApi.Metrics;
using Reviews.WebApi.Infrastructure;
using Serilog;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;

var builder = WebApplication.CreateBuilder(args);

// ---------- Платформа (Лаб. 05): Serilog, OpenTelemetry, health checks, service discovery, CorrelationId ----------
builder.AddServiceDefaults();

// ---------- Шари: кожен надає свій метод розширення ----------
builder.Services
    .AddApplication(builder.Configuration)         // MediatR + behaviors, валідатори, AutoMapper (Application)
    .AddInfrastructure(builder.Configuration);     // MongoDB: мапінг, контекст, репозиторії, запити, індекси, сідінг

// AutoMapper-профіль HTTP-контрактів (WebApi → команди)
builder.Services.AddAutoMapper(cfg =>
{
    var key = builder.Configuration["LuckyPenny:LicenseKey"];
    if (!string.IsNullOrWhiteSpace(key)) cfg.LicenseKey = key;
}, typeof(RequestProfile).Assembly);

// ---------- gRPC (Лаб. 06): окремий endpoint лише HTTP/2 (Kestrel:Endpoints:grpc в appsettings.json) ----------
builder.Services.AddGrpc(o =>
{
    o.Interceptors.Add<GrpcLoggingInterceptor>();
    o.EnableDetailedErrors = builder.Environment.IsDevelopment();
});

builder.Services.AddControllers();
builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = ctx =>
    ctx.ProblemDetails.Extensions["traceId"] = ctx.HttpContext.TraceIdentifier);
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

// ---------- Лаб. 07: health checks (reviews-db + gRPC Health) і бізнес-метрики ----------
builder.Services.AddReviewsHealthChecks();
builder.Services.AddSingleton<ReviewMetrics>();
// першим у pipeline MediatR (найзовнішній), щоб виміряти і відхилені валідацією запити
builder.Services.Insert(0, ServiceDescriptor.Transient(typeof(MediatR.IPipelineBehavior<,>), typeof(MetricsBehavior<,>)));

// ---------- Лаб. 08: споживач подій Каталогу (RabbitMQ) → movieTitle у відгуках і обговореннях ----------
builder.AddEventBus();                                   // Aspire.RabbitMQ.Client: AddRabbitMQClient("messaging") + health check
builder.Services.AddScoped<MovieRenamedHandler>();
builder.Services.AddEventConsumer(CatalogSubscription.Reviews, events => events
    .On<MovieRenamedIntegrationEvent, MovieRenamedHandler>());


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
        o.Audience = "reviews_api";
        o.RequireHttpsMetadata = false;
        PlatformAuth.ConfigureExternal(o, PlatformAuth.IdentityServer, "role");
    })
    // Ч.3: Keycloak через Aspire service discovery ("keycloak"), realm CinemaRealm, audience = resource server
    .AddKeycloakJwtBearer(serviceName: "keycloak", realm: PlatformAuth.KeycloakRealm, authenticationScheme: PlatformAuth.Keycloak, o =>
    {
        o.Audience = "reviews-api";
        if (builder.Environment.IsDevelopment()) o.RequireHttpsMetadata = false;   // Keycloak у розробці — HTTP
        PlatformAuth.ConfigureExternal(o, PlatformAuth.Keycloak, "roles");
    });

// ---------- Авторизація: політика на КОЖЕН permission (відгуки — будь-який автентифікований користувач) + scope-політики IdentityServer (gRPC від Aggregator) ----------
builder.Services.AddAuthorizationBuilder()
    .AddScopePolicies("reviews.read", "reviews.write");
builder.Services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationHandler, PermissionAuthorizationHandler>();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(o =>
{
    o.SwaggerDoc("v1", new() { Title = "Cinema Reviews API", Version = "v1",
        Description = "Відгуки й обговорення фільмів (Проєкт №3: Clean Architecture + CQRS/MediatR + MongoDB)" });
    var xml = Path.Combine(AppContext.BaseDirectory, $"{Assembly.GetExecutingAssembly().GetName().Name}.xml");
    if (File.Exists(xml)) o.IncludeXmlComments(xml);
    o.AddPlatformSecurity(builder.Configuration, "reviews.read", "reviews.write");
});

var app = builder.Build();

app.UseCorrelationId();
app.UseSerilogRequestLogging(o =>
    o.MessageTemplate = "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0} ms");
app.UseExceptionHandler();

if (!app.Environment.IsProduction())
{
    app.UseSwagger();
    app.UseSwaggerUI(o => o.UseIdentityServerOAuth(app.Configuration));
}

app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapGrpcService<ReviewsGrpcService>();
app.MapGrpcHealthChecksService();
app.MapDefaultEndpoints();                                  // /health (з перевіркою MongoDB) і /alive
app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();

app.Run();

public partial class Program;
