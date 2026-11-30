using Platform.EventBus;

namespace Bookings.Api.IntegrationEvents;

// Контракти подій Каталогу з боку споживача. Сервіси не ділять збірку з подіями (слабка зв'язність):
// споживач тримає власну копію контракту з тими самими назвою типу (BasicProperties.Type) і полями JSON.
// Поля, які Bookings не потрібні (Language, HallId), просто не оголошено — System.Text.Json їх пропускає.

public sealed record ShowtimeScheduledIntegrationEvent(
    long ShowtimeId, long MovieId, string MovieTitle, string HallName, int Capacity,
    DateTime StartsAt, decimal Price) : IntegrationEvent;

public sealed record ShowtimeChangedIntegrationEvent(
    long ShowtimeId, long MovieId, string MovieTitle, string HallName, int Capacity,
    DateTime StartsAt, decimal Price, bool IsCancelled, string Change) : IntegrationEvent;

public sealed record MovieRenamedIntegrationEvent(long MovieId, short ReleaseYear, string OldTitle, string NewTitle) : IntegrationEvent;

public static class CatalogSubscription
{
    /// <summary>Окрема черга сервісу бронювань на exchange catalog-events (+ DLX catalog-events.dlx → bookings.catalog-sync.dlq).</summary>
    public static readonly EventSubscription Bookings = new(
        Queue: "bookings.catalog-sync",
        Exchange: EventTopology.CatalogExchange,
        RoutingKeys: ["showtime.scheduled", "showtime.changed", "movie.renamed"]);
}
