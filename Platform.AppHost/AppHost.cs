// Оркестрація платформи .NET Aspire: одна команда піднімає бази даних, Redis, RabbitMQ, Keycloak, Auth Service,
// IdentityServer, мікросервіси,
// Aggregator і API Gateway.   dotnet run --project Platform.AppHost
// Порядок запуску (WaitFor): БД → сервіси → Aggregator → Gateway.
var builder = DistributedApplication.CreateBuilder(args);

// ---------- Бази даних (контейнери з постійним сховищем) ----------
// Пароль SQL Server — параметр-секрет (user-secrets AppHost: Parameters:sql-password), а не текст у коді.
var sqlPassword = builder.AddParameter("sql-password", secret: true);
var sql = builder.AddSqlServer("sql", sqlPassword)
                 .WithDataVolume("cinema-sql-data")
                 .WithEnvironment("MSSQL_MEMORY_LIMITMB", "1024")   // Лаб. 10: SQL Server і в кластері (minikube), і локально — не більше 1 ГБ
                 .WithLifetime(ContainerLifetime.Persistent);

// Імена баз = імена рядків підключення в appsettings сервісів (ConnectionStrings:<ім'я>)
var bookingDb = sql.AddDatabase("CinemaBooking");             // Лаб. 02
var catalogDb = sql.AddDatabase("CinemaCatalog");             // Лаб. 03
var identityDb = sql.AddDatabase("IdentityDb");               // Лаб. 09, Ч.1: ОКРЕМА база користувачів Auth Service

// mongo:7 — MongoDB 8.x не стартує на ядрах Linux 6.19–7.0.13 (SERVER-121912) у Docker Desktop
var mongo = builder.AddMongoDB("mongo")
                   .WithImageTag("7")
                   .WithDataVolume("cinema-mongo-data")
                   .WithLifetime(ContainerLifetime.Persistent);
var reviewsDb = mongo.AddDatabase("reviewsdb", databaseName: "cinema_reviews");   // Лаб. 04

// ---------- Redis (Лаб. 06): L2-кеш каталогу і кеш агрегованих відповідей ----------
var redis = builder.AddRedis("redis")
                   .WithDataVolume("cinema-redis-data")
                   .WithLifetime(ContainerLifetime.Persistent);

// ---------- RabbitMQ (Лаб. 08): брокер інтеграційних подій Каталогу ----------
// Ім'я ресурсу "messaging" = ім'я рядка підключення, яке читає AddRabbitMQClient("messaging") у сервісах.
// Логін/пароль генерує Aspire (параметри messaging-username/-password зберігаються в user-secrets AppHost).
// Volume: черги/повідомлення durable/persistent переживають перезапуск брокера; Management UI — http://localhost:15672.
var rabbit = builder.AddRabbitMQ("messaging")
                    .WithDataVolume("cinema-rabbitmq-data")
                    .WithManagementPlugin(port: 15672)
                    .WithLifetime(ContainerLifetime.Persistent);

// ---------- Лаб. 09: секрети безпеки — параметри Aspire (генеруються й зберігаються в user-secrets AppHost) ----------
// jwt-secret — спільний ключ HMAC Auth Service (підписує) і сервісів (перевіряють); не в коді й не в appsettings.
var jwtSecret = builder.AddParameter("jwt-secret",
    new GenerateParameterDefault { MinLength = 64, Special = false }, secret: true, persist: true);
var authAdminPassword = builder.AddParameter("auth-admin-password",
    new GenerateParameterDefault { MinLength = 16, Special = false, MinUpper = 1, MinLower = 1, MinNumeric = 1 }, secret: true, persist: true);
var aggregatorSecret = builder.AddParameter("aggregator-client-secret",
    new GenerateParameterDefault { MinLength = 32, Special = false }, secret: true, persist: true);

// ---------- Лаб. 09, Ч.2: Duende IdentityServer на ОКРЕМОМУ SQL Server (ізоляція даних безпеки від бізнес-баз) ----------
var identityServerDb = builder.AddSqlServer("identityserver-sql", sqlPassword)
                              .WithDataVolume("cinema-identityserver-sql-data")
                              .WithEnvironment("MSSQL_MEMORY_LIMITMB", "768")
                              .WithLifetime(ContainerLifetime.Persistent)
                              .AddDatabase("IdentityServerDb");
var identityServer = builder.AddProject<Projects.Platform_IdentityServer>("identityserver")
       .WithReference(identityServerDb).WaitFor(identityServerDb)
       .WithEnvironment("IdentityServer__Clients__AggregatorSecret", aggregatorSecret)
       .WithHttpHealthCheck("/health/live");
var identityServerUrl = identityServer.GetEndpoint("http");

// ---------- Лаб. 09, Ч.3: Keycloak (траєкторія Б — Aspire-інтеграція), realm і клієнтів створює Pulumi (infra/keycloak) ----------
// 8090, бо 8080 на цьому Mac зайнятий іншим проєктом. Volume зберігає realm і користувачів між перезапусками.
var keycloak = builder.AddKeycloak("keycloak", 8090)
                      .WithDataVolume("cinema-keycloak-data")
                      // Лаб. 10: у кластері Keycloak стартує командою start (production) — дозволяємо HTTP всередині кластера
                      .WithEnvironment("KC_HTTP_ENABLED", "true")
                      .WithEnvironment("KC_HOSTNAME_STRICT", "false")
                      .WithLifetime(ContainerLifetime.Persistent);

// ---------- Лаб. 09, Ч.1: Auth Service (ASP.NET Identity + JWT) ----------
var auth = builder.AddProject<Projects.Auth_Api>("auth-api")
       .WithReference(identityDb).WaitFor(identityDb)
       .WithEnvironment("Jwt__SecretKey", jwtSecret)
       .WithEnvironment("Auth__Admin__Password", authAdminPassword)
       .WithHttpHealthCheck("/health/ready");

// ---------- Мікросервіси (ім'я ресурсу = логічне ім'я для service discovery) ----------
var bookings = builder.AddProject<Projects.Bookings_Api>("bookings-api")
       .WithReference(bookingDb).WaitFor(bookingDb)
       .WithEnvironment("Database__ApplyScripts", "true")     // порожня БД -> скрипти db/p1 Лаб. 01
       .WithReference(rabbit).WaitFor(rabbit)                 // Лаб. 08: споживач подій Каталогу (черга bookings.catalog-sync)
       .WithSecurity(jwtSecret, identityServerUrl, keycloak)  // Лаб. 09: валідація JWT трьох IdP
       .WithHttpHealthCheck("/health/ready");                 // Лаб. 07: Dashboard показує стан, WaitFor чекає Healthy

var catalog = builder.AddProject<Projects.Catalog_Api>("catalog-api")
       .WithEnvironment("Database__SeedOnStartup", "true")    // Лаб. 10: демо-дані й у кластері (Production)
       .WithReference(catalogDb).WaitFor(catalogDb)           // схема — міграцією EF Core
       .WithReference(redis).WaitFor(redis)                   // дворівневий кеш L1 → L2 (Redis)
       .WithReference(rabbit).WaitFor(rabbit)                 // Лаб. 08: публікатор подій (exchange catalog-events)
       .WithSecurity(jwtSecret, identityServerUrl, keycloak)
       .WithHttpHealthCheck("/health/ready");

var reviews = builder.AddProject<Projects.Reviews_WebApi>("reviews-api")
       .WithReference(reviewsDb).WaitFor(reviewsDb)           // індекси й сідінг — сам сервіс
       .WithReference(rabbit).WaitFor(rabbit)                 // Лаб. 08: споживач movie.renamed (черга reviews.catalog-sync)
       .WithSecurity(jwtSecret, identityServerUrl, keycloak)
       .WithHttpHealthCheck("/health/ready");

// ---------- Лаб. 09: демо-сервіс платежів (permission-based авторизація, доступ лише admin) ----------
var payments = builder.AddProject<Projects.Payments_Api>("payments-api")
       .WithSecurity(jwtSecret, identityServerUrl, keycloak)
       .WithHttpHealthCheck("/health/live");

// ---------- Aggregator: опитує сервіси паралельно ----------
var aggregator = builder.AddProject<Projects.Platform_Aggregator>("aggregator")
       .WithReference(bookings).WithReference(catalog).WithReference(reviews)
       .WithReference(redis).WaitFor(redis)                   // кеш агрегованих відповідей (TTL 30 с)
       .WaitFor(bookings).WaitFor(catalog).WaitFor(reviews)   // тепер чекає Healthy, а не лише запущений
       .WithSecurity(jwtSecret, identityServerUrl, keycloak)
       .WithEnvironment("IdentityServer__ClientSecret", aggregatorSecret)   // Лаб. 09: Client Credentials
       .WaitFor(identityServer)
       .WithHttpHealthCheck("/health/ready");

// ---------- API Gateway: єдина точка входу на ФІКСОВАНОМУ порту ----------
// 5050, а не 5000: на macOS порт 5000 зайнятий AirPlay Receiver.
builder.AddProject<Projects.Platform_ApiGateway>("gateway")
       .WithHttpEndpoint(port: 5050, name: "http")
       .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")   // Лаб. 09: локальний Keycloak по HTTP (RequireHttpsMetadata=false)
       .WithExternalHttpEndpoints()
       .WithReference(bookings).WithReference(catalog).WithReference(reviews)
       .WithReference(aggregator)
       .WithReference(auth).WithReference(payments)           // Лаб. 09: /auth/**, /users/**, /api/payments/**
       .WithSecurity(jwtSecret, identityServerUrl, keycloak)  // Gateway валідує JWT перед проксіюванням
       .WaitFor(aggregator).WaitFor(auth)
       .WithHttpHealthCheck("/health/live");

// ---------- Лаб. 10: сервісам потрібні лише ConnectionStrings__* і services__* (service discovery) ----------
// Без окремих змінних HOST/PORT/PASSWORD/URI на кожне посилання: менше дублювання паролів у середовищі контейнерів
// і в маніфестах Kubernetes, які генерує aspirate (Platform.AppHost/aspirate-output).
foreach (var project in builder.Resources.OfType<ProjectResource>().ToList())
    builder.CreateResourceBuilder(project).WithReferenceEnvironment(
        ReferenceEnvironmentInjectionFlags.ConnectionString | ReferenceEnvironmentInjectionFlags.ServiceDiscovery);

builder.Build().Run();

/// <summary>Лаб. 09: спільні налаштування безпеки для сервісів, що ВАЛІДУЮТЬ токени всіх трьох Identity Provider.</summary>
internal static class SecurityExtensions
{
    public static IResourceBuilder<ProjectResource> WithSecurity(this IResourceBuilder<ProjectResource> project,
        IResourceBuilder<ParameterResource> jwtSecret, EndpointReference identityServer, IResourceBuilder<KeycloakResource> keycloak) =>
        project.WithEnvironment("Jwt__SecretKey", jwtSecret)                 // Ч.1: ключ перевірки підпису Auth Service
               .WithEnvironment("IdentityServer__Authority", identityServer)  // Ч.2: Authority → discovery document
               .WithReference(keycloak).WaitFor(keycloak);                    // Ч.3: AddKeycloakJwtBearer("keycloak", ...)
}
