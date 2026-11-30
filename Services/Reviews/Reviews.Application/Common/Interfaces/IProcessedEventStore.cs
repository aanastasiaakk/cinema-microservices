namespace Reviews.Application.Common.Interfaces;

/// <summary>
/// Лаб. 08: журнал оброблених інтеграційних подій (колекція processedEvents, унікальний індекс за eventId).
/// </summary>
public interface IProcessedEventStore
{
    Task<bool> IsProcessedAsync(Guid eventId, CancellationToken ct = default);
    /// <summary>Позначити подію обробленою. false — її вже позначив інший (паралельний) обробник.</summary>
    Task<bool> TryMarkProcessedAsync(Guid eventId, string eventType, DateTime occurredAt, CancellationToken ct = default);
}
