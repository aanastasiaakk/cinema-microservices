using Microsoft.Extensions.Logging;

namespace Catalog.Bll.Events;

/// <summary>Самодостатній знімок сеансу для подій: споживачам не треба звертатися до Каталогу по дані.</summary>
public sealed record ShowtimeSnapshot(
    long ShowtimeId, long MovieId, string MovieTitle, int HallId, string HallName, int Capacity,
    DateTime StartsAt, decimal Price, string Language, bool IsCancelled);

/// <summary>
/// Порт публікації інтеграційних подій Каталогу (BLL не знає про RabbitMQ). Реалізація — Catalog.Api/IntegrationEvents.
/// Сервіси викликають його ЛИШЕ ПІСЛЯ успішного SaveChangesAsync: якщо БД не зберегла зміни, подія не йде.
/// </summary>
public interface ICatalogEventPublisher
{
    Task ShowtimeScheduledAsync(ShowtimeSnapshot showtime, CancellationToken ct);
    /// <summary>change: price | cancelled.</summary>
    Task ShowtimeChangedAsync(ShowtimeSnapshot showtime, string change, CancellationToken ct);
    Task MovieRenamedAsync(long movieId, short releaseYear, string oldTitle, string newTitle, CancellationToken ct);
}

/// <summary>За замовчуванням (без шини подій) — лише лог.</summary>
public sealed class NullCatalogEventPublisher(ILogger<NullCatalogEventPublisher> logger) : ICatalogEventPublisher
{
    public Task ShowtimeScheduledAsync(ShowtimeSnapshot showtime, CancellationToken ct) => Skip("ShowtimeScheduled");
    public Task ShowtimeChangedAsync(ShowtimeSnapshot showtime, string change, CancellationToken ct) => Skip("ShowtimeChanged");
    public Task MovieRenamedAsync(long movieId, short releaseYear, string oldTitle, string newTitle, CancellationToken ct) => Skip("MovieRenamed");

    private Task Skip(string type)
    {
        logger.LogDebug("No event publisher configured, {EventType} skipped", type);
        return Task.CompletedTask;
    }
}
