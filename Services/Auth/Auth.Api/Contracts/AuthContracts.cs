using System.ComponentModel.DataAnnotations;

namespace Auth.Api.Contracts;

public sealed record RegisterRequest(
    [Required, StringLength(50, MinimumLength = 3), RegularExpression("^[a-zA-Z0-9_.-]+$")] string Username,
    [Required, EmailAddress] string Email,
    [Required, StringLength(100, MinimumLength = 8)] string Password,
    [StringLength(100)] string? DisplayName);

public sealed record LoginRequest([Required] string Login, [Required] string Password);

/// <summary>Refresh-токен зазвичай приходить у HttpOnly cookie; тіло — запасний варіант для клієнтів без cookie.</summary>
public sealed record RefreshRequest(string? RefreshToken);

public sealed record VerifyEmailRequest([Required] string UserId, [Required] string Token);
public sealed record EmailRequest([Required, EmailAddress] string Email);
public sealed record ResetPasswordRequest(
    [Required, EmailAddress] string Email, [Required] string Token,
    [Required, StringLength(100, MinimumLength = 8)] string NewPassword);
public sealed record ChangePasswordRequest(
    [Required] string CurrentPassword, [Required, StringLength(100, MinimumLength = 8)] string NewPassword);

/// <summary>Відповідь login/refresh: access token у ТІЛІ, refresh token — лише в cookie.</summary>
public sealed record TokenResponse(string AccessToken, string TokenType, DateTime ExpiresAt, string UserId, string Username, IReadOnlyList<string> Roles);

public sealed record UserDto(string Id, string Username, string Email, bool EmailConfirmed, string? DisplayName,
                             string? PhoneNumber, DateTime CreatedAt, bool LockedOut, IReadOnlyList<string> Roles);
public sealed record UpdateUserRequest([StringLength(100)] string? DisplayName, [Phone] string? PhoneNumber);
public sealed record AssignRoleRequest([Required] string Role);
public sealed record RefreshTokenDto(long Id, DateTime CreatedAt, DateTime ExpiresAt, string? CreatedByIp,
                                     DateTime? RevokedAt, string? ReasonRevoked, bool IsActive);
