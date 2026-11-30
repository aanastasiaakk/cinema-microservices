using Auth.Api.Contracts;
using Auth.Api.Data;
using Auth.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using System.Text;

namespace Auth.Api.Controllers;

/// <summary>
/// Ч.1 — ендпоінти Auth Service (Таблиця 2): реєстрація, вхід, оновлення/відкликання токенів, вихід,
/// підтвердження email, відновлення та зміна пароля. Через Gateway: /auth/** → auth-api.
/// </summary>
[ApiController]
[Route("auth")]
[Produces("application/json")]
public sealed class AuthController(
    UserManager<ApplicationUser> users, SignInManager<ApplicationUser> signIn, IJwtTokenService jwt,
    RefreshTokenService refreshTokens, IEmailSender email, IOptions<JwtSettings> jwtOptions,
    IConfiguration config, ILogger<AuthController> logger) : ControllerBase
{
    private JwtSettings Jwt => jwtOptions.Value;
    private string? Ip => HttpContext.Connection.RemoteIpAddress?.ToString();
    private string PublicUrl => (config["Auth:PublicUrl"] ?? $"{Request.Scheme}://{Request.Host}").TrimEnd('/');

    /// <summary>Реєстрація: роль User автоматично, лист з токеном підтвердження. Вхід — лише після підтвердження email.</summary>
    [HttpPost("register")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Register(RegisterRequest request, CancellationToken ct)
    {
        var user = new ApplicationUser { UserName = request.Username, Email = request.Email, DisplayName = request.DisplayName };
        var result = await users.CreateAsync(user, request.Password);
        if (!result.Succeeded) return IdentityProblem(result);

        await users.AddToRoleAsync(user, Roles.User);
        await SendVerificationAsync(user, ct);
        logger.LogInformation("User {UserId} ({Username}) registered, verification email sent", user.Id, user.UserName);
        return StatusCode(StatusCodes.Status201Created, new { user.Id, user.UserName, user.Email, emailConfirmed = false });
    }

    /// <summary>Вхід: access token у тілі відповіді, refresh token — у HttpOnly cookie. Lockout після 5 невдалих спроб.</summary>
    [HttpPost("login")]
    [AllowAnonymous]
    [ProducesResponseType<TokenResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<TokenResponse>> Login(LoginRequest request, CancellationToken ct)
    {
        var user = request.Login.Contains('@') ? await users.FindByEmailAsync(request.Login) : await users.FindByNameAsync(request.Login);
        if (user is null) return Problem(statusCode: 401, title: "Invalid credentials");

        var check = await signIn.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: true);
        if (check.IsLockedOut) return Problem(statusCode: 403, title: "Account is locked out", detail: "Too many failed attempts, try again later");
        if (check.IsNotAllowed || !user.EmailConfirmed)
            return Problem(statusCode: 403, title: "Email is not confirmed", detail: "Confirm the email first (POST /auth/verify-email)");
        if (!check.Succeeded)
        {
            logger.LogWarning("Failed login for {UserId} from {Ip}", user.Id, Ip);
            return Problem(statusCode: 401, title: "Invalid credentials");
        }
        return Ok(await IssueTokensAsync(user, ct));
    }

    /// <summary>Новий access token за refresh token (cookie). Ротація: старий refresh відкликається, у cookie — новий.</summary>
    [HttpPost("refresh-token")]
    [AllowAnonymous]
    public async Task<ActionResult<TokenResponse>> RefreshToken(RefreshRequest? request, CancellationToken ct)
    {
        var token = Request.Cookies[Jwt.RefreshCookieName] ?? request?.RefreshToken;
        if (string.IsNullOrEmpty(token)) return Problem(statusCode: 401, title: "Refresh token is missing");

        var (status, user, newToken) = await refreshTokens.RotateAsync(token, Ip, ct);
        if (status != RefreshTokenService.RotationStatus.Rotated)
        {
            Response.Cookies.Delete(Jwt.RefreshCookieName, CookieOptions());
            return Problem(statusCode: 401, title: "Invalid refresh token", detail: status.ToString());
        }
        SetRefreshCookie(newToken!);
        var roles = await users.GetRolesAsync(user!);
        var (access, expires) = jwt.GenerateAccessToken(user!, roles);
        return Ok(new TokenResponse(access, "Bearer", expires, user!.Id, user.UserName!, roles.ToList()));
    }

    /// <summary>Відкликати refresh token (свій). Адміністратор може відкликати будь-який.</summary>
    [HttpPost("revoke-token")]
    [Authorize]
    public async Task<IActionResult> RevokeToken(RefreshRequest? request, CancellationToken ct)
    {
        var token = request?.RefreshToken ?? Request.Cookies[Jwt.RefreshCookieName];
        if (string.IsNullOrEmpty(token)) return Problem(statusCode: 400, title: "Refresh token is required");
        var owner = User.IsInRole(Roles.Admin) ? null : User.UserId();
        if (!await refreshTokens.RevokeAsync(token, owner, Ip, "Revoked by user", ct))
            return Problem(statusCode: 404, title: "Active refresh token not found");
        if (token == Request.Cookies[Jwt.RefreshCookieName]) Response.Cookies.Delete(Jwt.RefreshCookieName, CookieOptions());
        return NoContent();
    }

    /// <summary>Вихід: відкликає refresh token з cookie і видаляє cookie (access token доживає свої ≤ 15 хв).</summary>
    [HttpPost("logout")]
    [Authorize]
    public async Task<IActionResult> Logout(CancellationToken ct)
    {
        var token = Request.Cookies[Jwt.RefreshCookieName];
        if (!string.IsNullOrEmpty(token)) await refreshTokens.RevokeAsync(token, User.UserId(), Ip, "Logout", ct);
        Response.Cookies.Delete(Jwt.RefreshCookieName, CookieOptions());
        logger.LogInformation("User {UserId} logged out", User.UserId());
        return NoContent();
    }

    /// <summary>Підтвердження email одноразовим токеном (після успіху security stamp змінюється — токен більше не діє).</summary>
    [HttpPost("verify-email")]
    [AllowAnonymous]
    public async Task<IActionResult> VerifyEmail(VerifyEmailRequest request)
    {
        var user = await users.FindByIdAsync(request.UserId);
        if (user is null) return Problem(statusCode: 400, title: "Invalid verification token");
        if (user.EmailConfirmed) return Problem(statusCode: 400, title: "Email is already confirmed");
        var result = await users.ConfirmEmailAsync(user, Decode(request.Token));
        if (!result.Succeeded) return IdentityProblem(result, "Invalid or expired verification token");
        await users.UpdateSecurityStampAsync(user);                       // одноразовість токена
        logger.LogInformation("Email of user {UserId} confirmed", user.Id);
        return NoContent();
    }

    /// <summary>Повторний лист підтвердження. Відповідь однакова для будь-якого email (не розкриваємо, хто зареєстрований).</summary>
    [HttpPost("resend-verification")]
    [AllowAnonymous]
    public async Task<IActionResult> ResendVerification(EmailRequest request, CancellationToken ct)
    {
        var user = await users.FindByEmailAsync(request.Email);
        if (user is { EmailConfirmed: false }) await SendVerificationAsync(user, ct);
        return Accepted();
    }

    /// <summary>Запит на скидання пароля: лист з одноразовим токеном (дійсний 2 години). Відповідь завжди 202.</summary>
    [HttpPost("forgot-password")]
    [AllowAnonymous]
    public async Task<IActionResult> ForgotPassword(EmailRequest request, CancellationToken ct)
    {
        var user = await users.FindByEmailAsync(request.Email);
        if (user is { EmailConfirmed: true })
        {
            var token = Encode(await users.GeneratePasswordResetTokenAsync(user));
            var link = $"{PublicUrl}/auth/reset-password?email={Uri.EscapeDataString(user.Email!)}&token={token}";
            await email.SendAsync(user.Email!, "Скидання пароля", $"Токен скидання пароля: {token}", link, ct);
            logger.LogInformation("Password reset requested for {UserId}", user.Id);
        }
        return Accepted();
    }

    /// <summary>Скидання пароля за токеном; після успіху відкликаються ВСІ refresh-токени користувача.</summary>
    [HttpPost("reset-password")]
    [AllowAnonymous]
    public async Task<IActionResult> ResetPassword(ResetPasswordRequest request, CancellationToken ct)
    {
        var user = await users.FindByEmailAsync(request.Email);
        if (user is null) return Problem(statusCode: 400, title: "Invalid or expired reset token");
        var result = await users.ResetPasswordAsync(user, Decode(request.Token), request.NewPassword);   // змінює security stamp → токен одноразовий
        if (!result.Succeeded) return IdentityProblem(result, "Invalid or expired reset token");
        var revoked = await refreshTokens.RevokeAllAsync(user.Id, Ip, "Password reset", ct);
        await users.ResetAccessFailedCountAsync(user);
        logger.LogInformation("Password of {UserId} reset, {Count} refresh tokens revoked", user.Id, revoked);
        return NoContent();
    }

    /// <summary>Зміна пароля (поточний + новий); інші сесії завершуються відкликанням refresh-токенів.</summary>
    [HttpPost("change-password")]
    [Authorize]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(User.UserId()!);
        if (user is null) return Problem(statusCode: 401, title: "User not found");
        var result = await users.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
        if (!result.Succeeded) return IdentityProblem(result);
        await refreshTokens.RevokeAllAsync(user.Id, Ip, "Password changed", ct);
        Response.Cookies.Delete(Jwt.RefreshCookieName, CookieOptions());
        return NoContent();
    }

    /// <summary>Лише Development: «скринька» mock-email сервісу (щоб узяти токен підтвердження в демо).</summary>
    [HttpGet("dev/emails")]
    [AllowAnonymous]
    [ApiExplorerSettings(IgnoreApi = true)]
    public IActionResult DevEmails([FromServices] IWebHostEnvironment env) =>
        env.IsDevelopment() ? Ok(DevEmailSender.Sent) : NotFound();

    // ---------- helpers ----------
    private async Task<TokenResponse> IssueTokensAsync(ApplicationUser user, CancellationToken ct)
    {
        var roles = await users.GetRolesAsync(user);
        var (access, expires) = jwt.GenerateAccessToken(user, roles);
        SetRefreshCookie(await refreshTokens.IssueAsync(user, Ip, ct));
        logger.LogInformation("User {UserId} logged in, roles {Roles}", user.Id, roles);
        return new TokenResponse(access, "Bearer", expires, user.Id, user.UserName!, roles.ToList());
    }

    private CookieOptions CookieOptions() => new()
    {
        HttpOnly = true,                                   // недоступний JavaScript (XSS не вкраде)
        Secure = Request.IsHttps,                          // у Production — лише HTTPS
        SameSite = SameSiteMode.Strict,                    // не надсилається з чужих сайтів (CSRF)
        Path = "/auth",                                    // лише на ендпоінти Auth Service
        Expires = DateTimeOffset.UtcNow.AddDays(Jwt.RefreshTokenDays)
    };

    private void SetRefreshCookie(string token) => Response.Cookies.Append(Jwt.RefreshCookieName, token, CookieOptions());

    private async Task SendVerificationAsync(ApplicationUser user, CancellationToken ct)
    {
        var token = Encode(await users.GenerateEmailConfirmationTokenAsync(user));
        var link = $"{PublicUrl}/auth/verify-email?userId={user.Id}&token={token}";
        await email.SendAsync(user.Email!, "Підтвердження email", $"userId: {user.Id}, токен: {token}", link, ct);
    }

    // токени Identity містять + / = — у листі та JSON передаємо їх у Base64Url
    private static string Encode(string token) => WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));
    private static string Decode(string token)
    {
        try { return Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(token)); }
        catch (FormatException) { return token; }
    }

    private ObjectResult IdentityProblem(IdentityResult result, string title = "Request failed") =>
        Problem(statusCode: 400, title: title, detail: string.Join(" ", result.Errors.Select(e => e.Description)));
}
