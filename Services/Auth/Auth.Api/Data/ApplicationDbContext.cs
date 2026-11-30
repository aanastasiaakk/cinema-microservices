using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Auth.Api.Data;

/// <summary>
/// База IdentityDb (окрема від бізнес-баз): AspNetUsers, AspNetRoles, AspNetUserRoles, AspNetUserClaims,
/// AspNetUserTokens… (IdentityDbContext) + RefreshTokens. Схема — міграціями EF Core (Migrations/).
/// </summary>
public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : IdentityDbContext<ApplicationUser>(options)
{
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.Entity<ApplicationUser>().Property(u => u.DisplayName).HasMaxLength(100);
        builder.Entity<RefreshToken>(e =>
        {
            e.ToTable("RefreshTokens");
            e.Property(t => t.TokenHash).HasMaxLength(64).IsRequired();
            e.HasIndex(t => t.TokenHash).IsUnique();
            e.HasIndex(t => new { t.UserId, t.ExpiresAt });
            e.Property(t => t.ReplacedByTokenHash).HasMaxLength(64);
            e.Property(t => t.CreatedByIp).HasMaxLength(45);
            e.Property(t => t.RevokedByIp).HasMaxLength(45);
            e.Property(t => t.ReasonRevoked).HasMaxLength(200);
            e.HasOne(t => t.User).WithMany(u => u.RefreshTokens).HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);
            e.Ignore(t => t.IsActive); e.Ignore(t => t.IsExpired); e.Ignore(t => t.IsRevoked);
        });
    }
}

/// <summary>Для dotnet ef migrations: контекст без запуску хоста (рядок підключення не використовується).</summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<ApplicationDbContext>
{
    public ApplicationDbContext CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<ApplicationDbContext>()
        .UseSqlServer("Server=localhost;Database=IdentityDb;Trusted_Connection=True;TrustServerCertificate=True").Options);
}
