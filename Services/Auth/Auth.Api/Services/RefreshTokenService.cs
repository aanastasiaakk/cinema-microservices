using Auth.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Auth.Api.Services;

/// <summary>
/// Refresh-токени в БД (таблиця RefreshTokens): створення (7 днів), РОТАЦІЯ (старий відкликається, новий створюється,
/// ланцюжок через ReplacedByTokenHash), відкликання одного або всіх токенів користувача.
/// Повторне використання вже відкликаного токена = ознака крадіжки → відкликаються ВСІ активні токени користувача.
/// </summary>
public sealed class RefreshTokenService(ApplicationDbContext db, IJwtTokenService jwt, IOptions<JwtSettings> options,
                                        TimeProvider clock, ILogger<RefreshTokenService> logger)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<string> IssueAsync(ApplicationUser user, string? ip, CancellationToken ct)
    {
        var (token, hash) = jwt.GenerateRefreshToken();
        db.RefreshTokens.Add(new RefreshToken
        {
            UserId = user.Id, TokenHash = hash, CreatedAt = Now,
            ExpiresAt = Now.AddDays(options.Value.RefreshTokenDays), CreatedByIp = ip
        });
        await db.SaveChangesAsync(ct);
        return token;
    }

    public enum RotationStatus { Rotated, NotFound, Expired, Reused }

    /// <summary>Ротація: дійсний токен відкликається і замінюється новим (в одній транзакції SaveChanges).</summary>
    public async Task<(RotationStatus Status, ApplicationUser? User, string? NewToken)> RotateAsync(string token, string? ip, CancellationToken ct)
    {
        var hash = JwtTokenService.Hash(token);
        var stored = await db.RefreshTokens.Include(t => t.User).SingleOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (stored?.User is null) return (RotationStatus.NotFound, null, null);

        if (stored.IsRevoked)
        {
            // відкликаний токен прийшов знову: його вкрали або клієнт зламаний — закриваємо всю сесію користувача
            await RevokeAllAsync(stored.UserId, ip, "Reuse of revoked refresh token detected", ct);
            logger.LogWarning("Refresh token reuse for user {UserId} from {Ip}: all tokens revoked", stored.UserId, ip);
            return (RotationStatus.Reused, stored.User, null);
        }
        if (stored.IsExpired) return (RotationStatus.Expired, stored.User, null);

        var (newToken, newHash) = jwt.GenerateRefreshToken();
        stored.RevokedAt = Now; stored.RevokedByIp = ip; stored.ReasonRevoked = "Replaced by new token (rotation)";
        stored.ReplacedByTokenHash = newHash;
        db.RefreshTokens.Add(new RefreshToken
        {
            UserId = stored.UserId, TokenHash = newHash, CreatedAt = Now,
            ExpiresAt = Now.AddDays(options.Value.RefreshTokenDays), CreatedByIp = ip
        });
        await db.SaveChangesAsync(ct);
        return (RotationStatus.Rotated, stored.User, newToken);
    }

    /// <summary>Відкликати один токен. false — токена немає, він чужий або вже неактивний.</summary>
    public async Task<bool> RevokeAsync(string token, string? userId, string? ip, string reason, CancellationToken ct)
    {
        var hash = JwtTokenService.Hash(token);
        var stored = await db.RefreshTokens.SingleOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (stored is null || !stored.IsActive || (userId is not null && stored.UserId != userId)) return false;
        stored.RevokedAt = Now; stored.RevokedByIp = ip; stored.ReasonRevoked = reason;
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Відкликати всі активні токени (скидання / зміна пароля, виявлене повторне використання).</summary>
    public async Task<int> RevokeAllAsync(string userId, string? ip, string reason, CancellationToken ct)
    {
        var now = Now;
        return await db.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAt == null && t.ExpiresAt > now)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now).SetProperty(t => t.RevokedByIp, ip)
                                      .SetProperty(t => t.ReasonRevoked, reason), ct);
    }

    public Task<List<RefreshToken>> HistoryAsync(string userId, CancellationToken ct) =>
        db.RefreshTokens.AsNoTracking().Where(t => t.UserId == userId).OrderByDescending(t => t.CreatedAt).Take(50).ToListAsync(ct);
}
