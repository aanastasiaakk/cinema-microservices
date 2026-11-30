using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;

namespace Payments.Api.Controllers;

public sealed record PaymentDto(Guid Id, long BookingId, decimal Amount, string Status, string ProcessedBy, DateTime At);
public sealed record ProcessPaymentRequest([Range(1, long.MaxValue)] long BookingId, [Range(0.01, 100000)] decimal Amount);
public sealed record RefundRequest([Required] Guid PaymentId, [StringLength(200)] string? Reason);

/// <summary>
/// Таблиця 10 (Payments Service): кожен ендпоінт вимагає СВІЙ permission; за матрицею його має лише admin,
/// тож manager / user / guest отримують 403. Рішення приймає сервіс ЛОКАЛЬНО за токеном (PermissionAuthorizationHandler).
/// Стан — у пам'яті: це демо-сервіс, справжні платежі бронювань — у Bookings (Лаб. 02).
/// </summary>
[ApiController]
[Route("api/payments")]
[Microsoft.AspNetCore.Authorization.Authorize]
[Produces("application/json")]
public sealed class PaymentsController(ILogger<PaymentsController> logger) : ControllerBase
{
    private static readonly ConcurrentDictionary<Guid, PaymentDto> Store = new();

    /// <summary>GET /api/payments — payments:read.</summary>
    [HttpGet]
    [RequirePermission(Permissions.Payments.Read)]
    public ActionResult<IReadOnlyList<PaymentDto>> GetAll() => Store.Values.OrderByDescending(p => p.At).ToList();

    /// <summary>POST /api/payments/process — payments:process.</summary>
    [HttpPost("process")]
    [RequirePermission(Permissions.Payments.Process)]
    public ActionResult<PaymentDto> Process(ProcessPaymentRequest request)
    {
        var payment = new PaymentDto(Guid.NewGuid(), request.BookingId, request.Amount, "Succeeded", User.Identity?.Name ?? User.UserId() ?? "?", DateTime.UtcNow);
        Store[payment.Id] = payment;
        logger.LogInformation("Payment {PaymentId} for booking {BookingId}: {Amount} processed by {UserId}", payment.Id, request.BookingId, request.Amount, User.UserId());
        return Ok(payment);
    }

    /// <summary>POST /api/payments/refund — payments:refund.</summary>
    [HttpPost("refund")]
    [RequirePermission(Permissions.Payments.Refund)]
    public ActionResult<PaymentDto> Refund(RefundRequest request)
    {
        if (!Store.TryGetValue(request.PaymentId, out var payment)) return NotFound();
        var refunded = payment with { Status = "Refunded", At = DateTime.UtcNow };
        Store[payment.Id] = refunded;
        logger.LogInformation("Payment {PaymentId} refunded by {UserId}: {Reason}", payment.Id, User.UserId(), request.Reason);
        return Ok(refunded);
    }
}
