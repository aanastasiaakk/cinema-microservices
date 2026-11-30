using Catalog.Bll.Events;
using Platform.EventBus;

namespace Catalog.Api.IntegrationEvents;

/// <summary>
/// Адаптер порту BLL → RabbitMQ: перетворює знімки на інтеграційні події, додає CorrelationId поточного запиту
/// (X-Correlation-Id з Лаб. 05) і публікує в exchange catalog-events.
/// BLL викликає його вже ПІСЛЯ збереження змін; якщо брокер недоступний, помилка логується з усіма даними
/// події (зміна в БД уже зафіксована; гарантовану доставку дав би Transactional Outbox).
/// </summary>
public sealed class CatalogIntegrationEventPublisher(IEventPublisher publisher, IHttpContextAccessor http,
                                                     ILogger<CatalogIntegrationEventPublisher> logger) : ICatalogEventPublisher
{
    private string? CorrelationId => http.HttpContext?.Request.Headers[CorrelationIdMiddleware.HeaderName].ToString() is { Length: > 0 } id
        ? id : null;

    public Task ShowtimeScheduledAsync(ShowtimeSnapshot s, CancellationToken ct) =>
        PublishAsync(new ShowtimeScheduledIntegrationEvent(s.ShowtimeId, s.MovieId, s.MovieTitle, s.HallId, s.HallName,
            s.Capacity, s.StartsAt, s.Price, s.Language) { CorrelationId = CorrelationId },
            CatalogRoutingKeys.ShowtimeScheduled, ct);

    public Task ShowtimeChangedAsync(ShowtimeSnapshot s, string change, CancellationToken ct) =>
        PublishAsync(new ShowtimeChangedIntegrationEvent(s.ShowtimeId, s.MovieId, s.MovieTitle, s.HallId, s.HallName,
            s.Capacity, s.StartsAt, s.Price, s.Language, s.IsCancelled, change) { CorrelationId = CorrelationId },
            CatalogRoutingKeys.ShowtimeChanged, ct);

    public Task MovieRenamedAsync(long movieId, short releaseYear, string oldTitle, string newTitle, CancellationToken ct) =>
        PublishAsync(new MovieRenamedIntegrationEvent(movieId, releaseYear, oldTitle, newTitle) { CorrelationId = CorrelationId },
            CatalogRoutingKeys.MovieRenamed, ct);

    private async Task PublishAsync<T>(T @event, string routingKey, CancellationToken ct) where T : IntegrationEvent
    {
        try
        {
            await publisher.PublishAsync(@event, EventTopology.CatalogExchange, routingKey, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Failed to publish {EventType} {EventId} ({RoutingKey}) after the change was saved: {@Event}",
                typeof(T).Name, @event.EventId, routingKey, @event);
        }
    }
}
