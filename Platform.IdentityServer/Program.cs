using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Platform.IdentityServer;
using Platform.IdentityServer.Data;
using Platform.IdentityServer.Models;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

// ---------- Платформа (Лаб. 05): Serilog, OpenTelemetry, health checks, service discovery ----------
builder.AddServiceDefaults();

// ---------- ОКРЕМА база IdentityServerDb (окремий SQL Server identityserver-sql в AppHost): ізоляція даних безпеки ----------
var connectionString = builder.Configuration.GetConnectionString("IdentityServerDb")
    ?? throw new InvalidOperationException("Connection string 'IdentityServerDb' is missing");
var migrationsAssembly = typeof(Program).Assembly.GetName().Name;

builder.Services.AddRazorPages();                                       // Quickstart UI: login, consent, logout

builder.Services.AddDbContext<ApplicationDbContext>(o =>
    o.UseSqlServer(connectionString, sql => sql.MigrationsAssembly(migrationsAssembly).EnableRetryOnFailure(3)));
builder.Services.AddIdentity<ApplicationUser, IdentityRole>(o =>
    {
        o.Password.RequiredLength = 8;
        o.Lockout.MaxFailedAccessAttempts = 5;
    })
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddDefaultTokenProviders();

// ---------- Duende IdentityServer: ASP.NET Identity + EF Configuration Store + EF Operational Store ----------
builder.Services.AddIdentityServer(options =>
    {
        options.Events.RaiseErrorEvents = true;
        options.Events.RaiseInformationEvents = true;
        options.Events.RaiseFailureEvents = true;
        options.Events.RaiseSuccessEvents = true;
        options.EmitStaticAudienceClaim = false;
        if (builder.Environment.IsDevelopment())
        {
            // локально IdentityServer працює по HTTP: cookie з SameSite=None вимагають Secure і браузер їх відкидає
            options.Authentication.CookieSameSiteMode = SameSiteMode.Lax;
            options.Authentication.CheckSessionCookieSameSiteMode = SameSiteMode.Lax;
        }
        var licenseKey = builder.Configuration["IdentityServer:LicenseKey"];
        if (!string.IsNullOrWhiteSpace(licenseKey)) options.LicenseKey = licenseKey;   // Community Edition; без ключа — dev-режим
    })
    .AddAspNetIdentity<ApplicationUser>()
    .AddConfigurationStore(options =>                                   // Clients, ApiResources, ApiScopes, IdentityResources
        options.ConfigureDbContext = b => b.UseSqlServer(connectionString, sql => sql.MigrationsAssembly(migrationsAssembly)))
    .AddOperationalStore(options =>                                     // PersistedGrants, DeviceCodes, Keys
    {
        options.ConfigureDbContext = b => b.UseSqlServer(connectionString, sql => sql.MigrationsAssembly(migrationsAssembly));
        options.EnableTokenCleanup = true;
    })
    .AddLicenseSummary();

// локально IdentityServer працює по HTTP: cookie з SameSite=None браузер приймає лише з Secure, тому в Development — Lax
// (PostConfigure — після налаштувань AddAspNetIdentity, які ставлять SameSite=None для cookie входу)
if (builder.Environment.IsDevelopment())
    builder.Services.PostConfigureAll<Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions>(o =>
    {
        o.Cookie.SameSite = SameSiteMode.Lax;
        o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    });

var app = builder.Build();

// міграції трьох контекстів + перенесення Config у базу + демо-користувачі alice / bob
await SeedData.EnsureSeedDataAsync(app);

app.UseSerilogRequestLogging();
if (app.Environment.IsDevelopment()) app.UseDeveloperExceptionPage();
app.UseStaticFiles();
app.UseRouting();
app.UseIdentityServer();                                                // /connect/authorize, /connect/token, discovery
app.UseAuthorization();
app.MapRazorPages().RequireAuthorization();
app.MapDefaultEndpoints();

app.Run();
