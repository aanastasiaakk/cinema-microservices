using Microsoft.AspNetCore.Identity;

namespace Auth.Api.Data;

/// <summary>Користувач платформи: стандартні поля Identity (AspNetUsers) + профіль і refresh-токени.</summary>
public class ApplicationUser : IdentityUser
{
    public string? DisplayName { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public List<RefreshToken> RefreshTokens { get; set; } = [];
}

/// <summary>
/// Refresh-токен (власна таблиця RefreshTokens). У базі — лише SHA-256 хеш токена: витік бази не дає готових токенів.
/// Ротація: при оновленні старий токен отримує RevokedAt і ReplacedByTokenHash, створюється новий.
/// </summary>
public class RefreshToken
{
    public long Id { get; set; }
    public string UserId { get; set; } = "";
    public ApplicationUser? User { get; set; }
    public string TokenHash { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public string? CreatedByIp { get; set; }
    public DateTime? RevokedAt { get; set; }
    public string? RevokedByIp { get; set; }
    public string? ReasonRevoked { get; set; }
    public string? ReplacedByTokenHash { get; set; }

    public bool IsExpired => DateTime.UtcNow >= ExpiresAt;
    public bool IsRevoked => RevokedAt is not null;
    public bool IsActive => !IsRevoked && !IsExpired;
}
