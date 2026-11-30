using System.Security.Claims;
using Bookings.Bll.Interfaces;

namespace Bookings.Api.Security;

/// <summary>
/// Лаб. 09: claims токена в бізнес-логіці. Звичайний користувач бачить і змінює ЛИШЕ власні бронювання
/// (клієнт знаходиться за email з токена); персонал (admin / manager) і сервіси (client credentials, без sub) — усі.
/// </summary>
public sealed class CurrentUser(IHttpContextAccessor http, ICustomerService customers)
{
    private static readonly string[] StaffRoles = ["admin", "manager"];
    private ClaimsPrincipal User => http.HttpContext?.User ?? new ClaimsPrincipal();

    public string? UserId => User.UserId();

    /// <summary>Персонал або сервіс-клієнт (Client Credentials: токен без sub, лише client_id).</summary>
    public bool IsStaffOrService =>
        UserId is null && User.HasClaim(c => c.Type == "client_id")
        || User.Roles().Any(r => StaffRoles.Contains(r, StringComparer.OrdinalIgnoreCase));

    /// <summary>Id клієнта CinemaBooking, що відповідає email з токена (null — профілю ще немає).</summary>
    public async Task<long?> CustomerIdAsync(CancellationToken ct)
    {
        var email = User.Email();
        if (string.IsNullOrEmpty(email)) return null;
        return (await customers.FindByEmailAsync(email, ct))?.Id;
    }

    /// <summary>Чи може поточний користувач працювати з бронюваннями цього клієнта.</summary>
    public async Task<bool> CanAccessCustomerAsync(long customerId, CancellationToken ct) =>
        IsStaffOrService || await CustomerIdAsync(ct) == customerId;
}
