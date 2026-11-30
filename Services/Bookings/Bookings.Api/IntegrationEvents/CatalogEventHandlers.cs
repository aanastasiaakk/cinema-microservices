using Bookings.Dal.Interfaces;
using Bookings.Domain.Models;
using Platform.EventBus;

namespace Bookings.Api.IntegrationEvents;

/// <summary>
/// Спільний шаблон ідемпотентного обробника: одна транзакція Unit of Work на подію —
///   1) TryAdd(EventId) у dbo.ProcessedEvents (унікальний ключ); якщо вже є — дублікат, відкат, вихід;
///   2) бізнес-зміна копії даних;
///   3) Commit — EventId і зміна фіксуються РАЗОМ (збій до коміту → нічого не записано, повтор безпечний).
/// </summary>
public abstract class IdempotentCatalogHandler<TEvent>(IUnitOfWork uow, ILogger logger) : IIntegrationEventHandler<TEvent>
    where TEvent : IntegrationEvent
{
    public async Task HandleAsync(TEvent e, CancellationToken ct)
    {
        await uow.BeginTransactionAsync(ct: ct);
        try
        {
            if (!await uow.ProcessedEvents.TryAddAsync(e.EventId, typeof(TEvent).Name, CatalogSubscription.Bookings.Queue, e.OccurredAt, ct))
            {
                await uow.RollbackAsync(ct);
                logger.LogInformation("Duplicate {EventType} {EventId} skipped (already in ProcessedEvents), correlation {CorrelationId}",
                    typeof(TEvent).Name, e.EventId, e.CorrelationId);
                return;
            }
            await ApplyAsync(e, ct);
            await uow.CommitAsync(ct);
        }
        catch
        {
            await uow.RollbackAsync(ct);
            throw;
        }
    }

    protected IUnitOfWork Uow => uow;
    protected abstract Task ApplyAsync(TEvent e, CancellationToken ct);
}

/// <summary>Новий сеанс у Каталозі → новий рядок локальної копії dbo.Showtimes.</summary>
public sealed class ShowtimeScheduledHandler(IUnitOfWork uow, ILogger<ShowtimeScheduledHandler> logger)
    : IdempotentCatalogHandler<ShowtimeScheduledIntegrationEvent>(uow, logger)
{
    protected override async Task ApplyAsync(ShowtimeScheduledIntegrationEvent e, CancellationToken ct)
    {
        var applied = await Uow.Showtimes.UpsertFromCatalogAsync(new Showtime
        {
            Id = e.ShowtimeId, MovieId = e.MovieId, MovieTitle = e.MovieTitle, HallName = e.HallName,
            StartsAt = e.StartsAt, BasePrice = e.Price, Capacity = e.Capacity, IsCancelled = false
        }, e.OccurredAt, ct);
        logger.LogInformation("Showtime {ShowtimeId} (movie {MovieId} '{MovieTitle}', {StartsAt:u}, price {Price}) {Outcome} in local copy by {EventId}",
            e.ShowtimeId, e.MovieId, e.MovieTitle, e.StartsAt, e.Price, applied ? "added" : "skipped as stale", e.EventId);
    }
}

/// <summary>
/// Зміна сеансу (ціна, скасування) → оновлення копії dbo.Showtimes.
/// Квитки (dbo.Tickets.UnitPrice/StartsAt) — ЗНІМОК на момент покупки за політикою Лаб. 01, їх НЕ змінюємо.
/// </summary>
public sealed class ShowtimeChangedHandler(IUnitOfWork uow, ILogger<ShowtimeChangedHandler> logger)
    : IdempotentCatalogHandler<ShowtimeChangedIntegrationEvent>(uow, logger)
{
    protected override async Task ApplyAsync(ShowtimeChangedIntegrationEvent e, CancellationToken ct)
    {
        var applied = await Uow.Showtimes.UpsertFromCatalogAsync(new Showtime
        {
            Id = e.ShowtimeId, MovieId = e.MovieId, MovieTitle = e.MovieTitle, HallName = e.HallName,
            StartsAt = e.StartsAt, BasePrice = e.Price, Capacity = e.Capacity, IsCancelled = e.IsCancelled
        }, e.OccurredAt, ct);
        if (applied)
            logger.LogInformation("Showtime {ShowtimeId} copy updated ({Change}): price {Price}, cancelled {IsCancelled}; tickets keep purchase-time prices. Event {EventId}",
                e.ShowtimeId, e.Change, e.Price, e.IsCancelled, e.EventId);
        else
            logger.LogWarning("Showtime {ShowtimeId} change {Change} from {OccurredAt:o} is older than the local copy — skipped (out-of-order). Event {EventId}",
                e.ShowtimeId, e.Change, e.OccurredAt, e.EventId);
    }
}

/// <summary>Перейменування фільму → нова назва в усіх копіях його сеансів (не в квитках).</summary>
public sealed class MovieRenamedHandler(IUnitOfWork uow, ILogger<MovieRenamedHandler> logger)
    : IdempotentCatalogHandler<MovieRenamedIntegrationEvent>(uow, logger)
{
    protected override async Task ApplyAsync(MovieRenamedIntegrationEvent e, CancellationToken ct)
    {
        var rows = await Uow.Showtimes.RenameMovieAsync(e.MovieId, e.NewTitle, e.OccurredAt, ct);
        logger.LogInformation("Movie {MovieId} renamed '{OldTitle}' → '{NewTitle}': {Rows} showtime copies updated. Event {EventId}",
            e.MovieId, e.OldTitle, e.NewTitle, rows, e.EventId);
    }
}
