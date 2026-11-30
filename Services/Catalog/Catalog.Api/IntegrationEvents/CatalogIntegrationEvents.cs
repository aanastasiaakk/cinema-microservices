using Platform.EventBus;

namespace Catalog.Api.IntegrationEvents;

/// <summary>
/// Інтеграційні події Каталогу (власник даних про фільми, зали й сеанси) — exchange catalog-events.
/// Реалізують політику дублювання з Лаб. 01 (README, розділ 3):
///   showtime.scheduled / showtime.changed → копія Showtimes у CinemaBooking (MovieTitle, HallName, StartsAt, BasePrice, Capacity);
///   movie.renamed                         → копія назви: Showtimes.MovieTitle у CinemaBooking і movieTitle у відгуках/обговореннях.
/// Квитки (Tickets.MovieTitle/UnitPrice/StartsAt) — ЗНІМОК на момент покупки, події їх не змінюють.
/// </summary>
public static class CatalogRoutingKeys
{
    public const string ShowtimeScheduled = "showtime.scheduled";
    public const string ShowtimeChanged = "showtime.changed";
    public const string MovieRenamed = "movie.renamed";
}

/// <summary>Сеанс заплановано.</summary>
public sealed record ShowtimeScheduledIntegrationEvent(
    long ShowtimeId, long MovieId, string MovieTitle, int HallId, string HallName, int Capacity,
    DateTime StartsAt, decimal Price, string Language) : IntegrationEvent;

/// <summary>Сеанс змінено (Change: price | cancelled) — повний знімок полів, без «дельт».</summary>
public sealed record ShowtimeChangedIntegrationEvent(
    long ShowtimeId, long MovieId, string MovieTitle, int HallId, string HallName, int Capacity,
    DateTime StartsAt, decimal Price, string Language, bool IsCancelled, string Change) : IntegrationEvent;

/// <summary>Фільм перейменовано.</summary>
public sealed record MovieRenamedIntegrationEvent(long MovieId, short ReleaseYear, string OldTitle, string NewTitle) : IntegrationEvent;
