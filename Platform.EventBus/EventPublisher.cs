using System.Text.Json;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;

namespace Platform.EventBus;

public interface IEventPublisher
{
    /// <summary>Публікує подію в exchange з routing key. Викликати ЛИШЕ після успішного збереження змін у БД.</summary>
    Task PublishAsync<T>(T @event, string exchange, string routingKey, CancellationToken ct = default) where T : IntegrationEvent;
}

/// <summary>
/// Publisher на RabbitMQ.Client 7 (асинхронний IChannel): JSON camelCase, persistent-доставка, ContentType,
/// MessageId = EventId, Type = назва події, заголовки x-correlation-id / x-schema-version і W3C traceparent.
/// Канал із publisher confirms: PublishAsync завершується, коли брокер підтвердив, що прийняв повідомлення.
/// </summary>
public sealed class RabbitMqEventPublisher(IConnection connection, EventBusMetrics metrics, ILogger<RabbitMqEventPublisher> logger)
    : IEventPublisher, IAsyncDisposable
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly HashSet<string> _declaredExchanges = [];
    private IChannel? _channel;

    public async Task PublishAsync<T>(T @event, string exchange, string routingKey, CancellationToken ct = default) where T : IntegrationEvent
    {
        var eventType = typeof(T).Name;
        using var activity = TracePropagation.StartPublishActivity(exchange, routingKey, @event, eventType);

        var props = new BasicProperties
        {
            Persistent = true,
            ContentType = "application/json",
            MessageId = @event.EventId.ToString(),
            Type = eventType,
            Timestamp = new AmqpTimestamp(new DateTimeOffset(@event.OccurredAt).ToUnixTimeSeconds()),
            Headers = new Dictionary<string, object?>
            {
                [EventHeaders.CorrelationId] = @event.CorrelationId,
                [EventHeaders.SchemaVersion] = @event.SchemaVersion,
                [EventHeaders.OccurredAt] = @event.OccurredAt.ToString("O")
            }
        };
        TracePropagation.Inject(props.Headers);
        var body = JsonSerializer.SerializeToUtf8Bytes(@event, EventBusJson.Options);

        await _lock.WaitAsync(ct);
        try
        {
            var channel = await GetChannelAsync(ct);
            if (_declaredExchanges.Add(exchange))
                await EventTopology.DeclareExchangeAsync(channel, exchange, ct);
            await channel.BasicPublishAsync(exchange, routingKey, mandatory: false, props, body, ct);
        }
        catch
        {
            _channel = null;                                     // наступна публікація відкриє новий канал
            throw;
        }
        finally
        {
            _lock.Release();
        }

        metrics.Published(eventType);
        logger.LogInformation("Published {EventType} {EventId} to {Exchange}/{RoutingKey}, correlation {CorrelationId}",
            eventType, @event.EventId, exchange, routingKey, @event.CorrelationId);
    }

    private async Task<IChannel> GetChannelAsync(CancellationToken ct)
    {
        if (_channel is { IsOpen: true }) return _channel;
        _channel = await connection.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true),
            cancellationToken: ct);
        _declaredExchanges.Clear();
        return _channel;
    }

    public async ValueTask DisposeAsync()
    {
        if (_channel is not null) await _channel.DisposeAsync();
        _lock.Dispose();
    }
}
