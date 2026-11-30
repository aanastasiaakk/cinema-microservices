namespace Auth.Api.Services;

/// <summary>Секція "Jwt": Issuer, Audience, SecretKey (≥ 32 байти, з user-secrets / параметра Aspire), час життя токенів.</summary>
public sealed class JwtSettings
{
    public const string SectionName = "Jwt";
    public string Issuer { get; set; } = Microsoft.Extensions.Hosting.JwtDefaults.Issuer;
    public string Audience { get; set; } = Microsoft.Extensions.Hosting.JwtDefaults.Audience;
    public string SecretKey { get; set; } = "";
    /// <summary>Access token — 15 хвилин: короткий, бо відкликати його до закінчення не можна.</summary>
    public int AccessTokenMinutes { get; set; } = 15;
    /// <summary>Refresh token — 7 днів, зберігається в БД і може бути відкликаний.</summary>
    public int RefreshTokenDays { get; set; } = 7;
    /// <summary>HttpOnly cookie з refresh-токеном (JavaScript його не бачить → захист від XSS).</summary>
    public string RefreshCookieName { get; set; } = "cinema_refresh";
}
