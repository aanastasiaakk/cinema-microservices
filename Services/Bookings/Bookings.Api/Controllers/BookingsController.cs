using System.ComponentModel.DataAnnotations;
using Bookings.Api.Security;
using Bookings.Bll.Dto;
using Bookings.Bll.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Bookings.Api.Controllers;

/// <summary>
/// Бронювання квитків (у методичці — Orders Service, Таблиця 8). Кожен ендпоінт має [RequirePermission]:
/// GET → bookings:read, POST → bookings:create, PUT → bookings:update, DELETE → bookings:delete,
/// POST {id}/approve → bookings:approve. Рішення приймає сервіс ЛОКАЛЬНО за токеном; немає permission → 403.
/// Звичайний користувач бачить лише власні бронювання (claims → <see cref="CurrentUser"/>).
/// </summary>
[ApiController]
[Route("api/bookings")]
[Authorize]
[Produces("application/json")]
public sealed class BookingsController(IBookingService bookings, IPaymentService payments, CurrentUser me) : ControllerBase
{
    /// <summary>Мої бронювання (персонал може вказати customerId).</summary>
    [HttpGet]
    [RequirePermission(Permissions.Bookings.Read)]
    public async Task<ActionResult<IReadOnlyList<BookingSummaryDto>>> GetList(
        [FromQuery] long? customerId, [FromQuery] string? status, [FromQuery] int page = 1, [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        var target = me.IsStaffOrService && customerId is not null ? customerId : await me.CustomerIdAsync(ct);
        if (target is null) return Ok(Array.Empty<BookingSummaryDto>());
        return Ok(await bookings.GetByCustomerAsync(target.Value, status, page, pageSize, ct));
    }

    /// <summary>Бронювання з квитками.</summary>
    [HttpGet("{id:long}")]
    [RequirePermission(Permissions.Bookings.Read)]
    [ProducesResponseType<BookingDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<BookingDto>> GetById(long id, CancellationToken ct)
    {
        var booking = await bookings.GetAsync(id, ct);
        return await me.CanAccessCustomerAsync(booking.CustomerId, ct) ? Ok(booking) : Forbid();
    }

    /// <summary>Створити бронювання з квитками (одна транзакція: Bookings + BookingDetails + Tickets).</summary>
    [HttpPost]
    [RequirePermission(Permissions.Bookings.Create)]
    [ProducesResponseType<BookingDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<BookingDto>> Create(CreateBookingDto input, CancellationToken ct)
    {
        if (!await me.CanAccessCustomerAsync(input.CustomerId, ct)) return Forbid();   // бронювати лише на себе
        var created = await bookings.CreateAsync(input, ct);
        return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
    }

    /// <summary>Змінити контактні дані бронювання.</summary>
    [HttpPut("{id:long}")]
    [RequirePermission(Permissions.Bookings.Update)]
    [ProducesResponseType<BookingDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<BookingDto>> Update(long id, UpdateBookingDto input, CancellationToken ct)
        => Ok(await bookings.UpdateDetailsAsync(id, input, ct));

    /// <summary>Передати на оплату: Created → AwaitingPayment.</summary>
    [HttpPost("{id:long}/submit")]
    [RequirePermission(Permissions.Bookings.Create)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Submit(long id, CancellationToken ct)
    {
        if (!await me.CanAccessCustomerAsync((await bookings.GetAsync(id, ct)).CustomerId, ct)) return Forbid();
        await bookings.SubmitAsync(id, ct);
        return NoContent();
    }

    /// <summary>
    /// Оплатити бронювання (одна транзакція: Payments + Bookings.Status = Paid).
    /// Заголовок Idempotency-Key обов'язковий: повтор з тим самим ключем не списує гроші вдруге (200 замість 201).
    /// </summary>
    [HttpPost("{id:long}/payments")]
    [RequirePermission(Permissions.Bookings.Create)]
    [ProducesResponseType<PaymentDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<PaymentDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<PaymentDto>> Pay(
        long id,
        [FromHeader(Name = "Idempotency-Key"), Required, MaxLength(100)] string idempotencyKey,
        PayBookingDto input,
        CancellationToken ct)
    {
        if (!await me.CanAccessCustomerAsync((await bookings.GetAsync(id, ct)).CustomerId, ct)) return Forbid();
        var result = await payments.PayAsync(id, idempotencyKey, input, ct);
        return result.Replayed
            ? Ok(result.Payment)
            : CreatedAtAction(nameof(GetPayments), new { id }, result.Payment);
    }

    /// <summary>Оплати бронювання.</summary>
    [HttpGet("{id:long}/payments")]
    [RequirePermission(Permissions.Bookings.Read)]
    [ProducesResponseType<IReadOnlyList<PaymentDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<PaymentDto>>> GetPayments(long id, CancellationToken ct)
    {
        if (!await me.CanAccessCustomerAsync((await bookings.GetAsync(id, ct)).CustomerId, ct)) return Forbid();
        return Ok(await payments.GetByBookingAsync(id, ct));
    }

    /// <summary>
    /// Підтвердити бронювання персоналом кінотеатру (approve): Paid → CheckedIn, не раніше ніж за годину до сеансу.
    /// Старий маршрут /check-in лишається синонімом.
    /// </summary>
    [HttpPost("{id:long}/approve")]
    [HttpPost("{id:long}/check-in")]
    [RequirePermission(Permissions.Bookings.Approve)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Approve(long id, CancellationToken ct)
    {
        await bookings.CheckInAsync(id, ct);
        return NoContent();
    }

    /// <summary>Скасувати (лише до оплати; інакше 409).</summary>
    [HttpPost("{id:long}/cancel")]
    [RequirePermission(Permissions.Bookings.Update)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Cancel(long id, CancelBookingDto input, CancellationToken ct)
    {
        await bookings.CancelAsync(id, input.Reason, ct);
        return NoContent();
    }

    /// <summary>М'яко видалити скасоване бронювання.</summary>
    [HttpDelete("{id:long}")]
    [RequirePermission(Permissions.Bookings.Delete)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        await bookings.DeleteAsync(id, ct);
        return NoContent();
    }
}
