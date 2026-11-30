using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Platform.IdentityServer.Data;

// Фабрики для dotnet ef migrations трьох контекстів (хост не запускається, рядок підключення не використовується).
internal static class DesignTime
{
    public const string Connection = "Server=localhost;Database=IdentityServerDb;Trusted_Connection=True;TrustServerCertificate=True";
    public static readonly string MigrationsAssembly = typeof(DesignTime).Assembly.GetName().Name!;
}

public sealed class ApplicationDbContextFactory : IDesignTimeDbContextFactory<ApplicationDbContext>
{
    public ApplicationDbContext CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<ApplicationDbContext>()
        .UseSqlServer(DesignTime.Connection, sql => sql.MigrationsAssembly(DesignTime.MigrationsAssembly)).Options);
}

public sealed class ConfigurationDbContextFactory : IDesignTimeDbContextFactory<ConfigurationDbContext>
{
    public ConfigurationDbContext CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<ConfigurationDbContext>()
        .UseSqlServer(DesignTime.Connection, sql => sql.MigrationsAssembly(DesignTime.MigrationsAssembly)).Options)
    { StoreOptions = new ConfigurationStoreOptions() };
}

public sealed class PersistedGrantDbContextFactory : IDesignTimeDbContextFactory<PersistedGrantDbContext>
{
    public PersistedGrantDbContext CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<PersistedGrantDbContext>()
        .UseSqlServer(DesignTime.Connection, sql => sql.MigrationsAssembly(DesignTime.MigrationsAssembly)).Options)
    { StoreOptions = new OperationalStoreOptions() };
}
