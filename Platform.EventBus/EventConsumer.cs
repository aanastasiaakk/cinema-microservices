using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Platform.EventBus;

/// <summary>Обробник одного типу події. Створюється в окремому DI-scope на кожне повідомлення.</summary>
public interface IIntegrationEventHandler<in TEvent> where TEvent : IntegrationEvent
{
    Task HandleAsync(TEvent @event, CancellationToken ct);
}

/// <summary>Реєстр: тип події (BasicProperties.Type) → CLR-тип і виклик обробника.</summary>
public sealed class EventHandlerRegistry
{
    internal readonly Dictionary<string, (Type EventType, Func<IServiceProvider, IntegrationEvent, CancellationToken, Task> Invoke)> Handlers = new();

    public EventHandlerRegistry On<TEvent, THandler>()
        where TEvent : IntegrationEvent
        where THandler : class, IIntegrationEventHandler<TEvent>
    {
        Handlers[typeof(TEvent).Name] = (typeof(TEvent),
            (sp, e, ct) => sp.GetRequiredService<THandler>().HandleAsync((TEvent)e, ct));
        return this;
    }
}

public sealed record ConsumerOptions(EventSubscription Subscription, EventHandlerRegistry Registry)
{
    public ushort PrefetchCount { get; init; } = 10;
    public int MaxRetries { get; init; } = 3;
    public int SupportedSchemaVersion { get; init; } = 1;
}

/// <summary>
/// Consumer як BackgroundService (RabbitMQ.Client 7, асинхронний IChannel):
///  • при старті оголошує топологію, BasicQos(prefetch 10), AsyncEventingBasicConsumer, BasicConsumeAsync(autoAck: false);
///  • успіх → BasicAck;
///  • ПОСТІЙНИЙ збій (некоректний JSON, невідомий тип, несумісна версія схеми, PermanentEventException)
///    → BasicNack(requeue: false) → dead-letter exchange → {queue}.dlq;
///  • ТИМЧАСОВИЙ збій (БД недоступна, таймаут) → повідомлення перепублікується В ТУ САМУ ЧЕРГУ (default exchange,
///    щоб не продублювати іншим підписникам) зі збільшеним x-retry-count, оригінал підтверджується; після MaxRetries — DLQ;
///  • кожне рішення логується з EventId, типом, CorrelationId, чергою; Activity типу Consumer продовжує trace публікації;
///  • коректна зупинка за stoppingToken.
/// </summary>
public sealed class EventConsumerService(IConnection connection, IServiceScopeFactory scopes, ConsumerOptions options,
                                         EventBusMetrics metrics, ILogger<EventConsumerService> logger) : BackgroundService
{
    private IChannel? _channel;
    private string Queue => options.Subscription.Queue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        for (var attempt = 1; !stoppingToken.IsCancellationRequested; attempt++)
        {
            try
            {
                _channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);
                await EventTopology.DeclareSubscriptionAsync(_channel, options.Subscription, stoppingToken);
                await _channel.BasicQosAsync(prefetchSize: 0, prefetchCount: options.PrefetchCount, global: false, stoppingToken);

                var consumer = new AsyncEventingBasicConsumer(_channel);
                consumer.ReceivedAsync += OnMessageAsync;
                await _channel.BasicConsumeAsync(Queue, autoAck: false, consumer, stoppingToken);
                logger.LogInformation("Consuming {Queue} (bindings {RoutingKeys} on {Exchange}), events {EventTypes}",
                    Queue, options.Subscription.RoutingKeys, options.Subscription.Exchange, options.Registry.Handlers.Keys);
                break;
            }
            catch (Exception ex) when (ex is not OperationCanceledException && attempt < 10)
            {
                logger.LogWarning("Cannot start consumer for {Queue} (attempt {Attempt}): {Error}", Queue, attempt, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
            }
        }

        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);       // споживання йде в обробнику ReceivedAsync
        }
        catch (OperationCanceledException)
        {
            // коректна зупинка застосунку
        }
    }

    public override async Task StopAsync(CancellationToken ct)
    {
        if (_channel is { IsOpen: true })
        {
            await _channel.CloseAsync(ct);
            logger.LogInformation("Consumer for {Queue} stopped", Queue);
        }
        await base.StopAsync(ct);
    }

    private async Task OnMessageAsync(object sender, BasicDeliverEventArgs ea)
    {
        var sw = Stopwatch.StartNew();
        var props = ea.BasicProperties;
        var eventType = props.Type ?? "unknown";
        var correlationId = TracePropagation.ReadHeader(props, EventHeaders.CorrelationId);
        var retry = int.TryParse(TracePropagation.ReadHeader(props, EventHeaders.RetryCount), out var r) ? r : 0;

        using var activity = TracePropagation.StartConsumerActivity(ea, Queue);
        activity?.SetTag("messaging.rabbitmq.retry_count", retry);
        using var scopeLog = logger.BeginScope(new Dictionary<string, object?>
        {
            ["CorrelationId"] = correlationId, ["EventId"] = props.MessageId, ["EventType"] = eventType, ["Queue"] = Queue
        });

        try
        {
            if (!options.Registry.Handlers.TryGetValue(eventType, out var handler))
                throw new PermanentEventException($"No handler for event type '{eventType}' in {Queue}");

            var schema = int.TryParse(TracePropagation.ReadHeader(props, EventHeaders.SchemaVersion), out var s) ? s : 1;
            if (schema > options.SupportedSchemaVersion)
                throw new PermanentEventException($"Unsupported schema version {schema} of {eventType} (max {options.SupportedSchemaVersion})");

            IntegrationEvent @event;
            try
            {
                @event = (IntegrationEvent?)JsonSerializer.Deserialize(ea.Body.Span, handler.EventType, EventBusJson.Options)
                         ?? throw new JsonException("Empty message body");
            }
            catch (JsonException ex)
            {
                throw new PermanentEventException($"Malformed JSON for {eventType}: {ex.Message}", ex);
            }

            logger.LogInformation("Received {EventType} {EventId} from {Queue}, attempt {Attempt}, correlation {CorrelationId}",
                eventType, @event.EventId, Queue, retry + 1, @event.CorrelationId);

            await using (var scope = scopes.CreateAsyncScope())
                await handler.Invoke(scope.ServiceProvider, @event, CancellationToken.None);

            await _channel!.BasicAckAsync(ea.DeliveryTag, multiple: false);
            metrics.Consumed(Queue, eventType, "ack", sw.Elapsed.TotalMilliseconds);
            logger.LogInformation("Ack {EventType} {EventId} from {Queue} in {ElapsedMs} ms", eventType, @event.EventId, Queue, sw.ElapsedMilliseconds);
        }
        catch (PermanentEventException ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            logger.LogError(ex, "Permanent failure of {EventType} message {MessageId} in {Queue}: {Reason}. Nack without requeue → DLQ {DeadLetterQueue}",
                eventType, props.MessageId, Queue, ex.Message, options.Subscription.DeadLetterQueue);
            await _channel!.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false);
            metrics.Consumed(Queue, eventType, "dead_letter", sw.Elapsed.TotalMilliseconds);
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            await RetryOrDeadLetterAsync(ea, eventType, retry, ex, sw);
        }
    }

    private async Task RetryOrDeadLetterAsync(BasicDeliverEventArgs ea, string eventType, int retry, Exception ex, Stopwatch sw)
    {
        var props = ea.BasicProperties;
        if (retry >= options.MaxRetries)
        {
            logger.LogError(ex, "{EventType} message {MessageId} failed after {Attempts} attempts in {Queue}. Nack → DLQ {DeadLetterQueue}",
                eventType, props.MessageId, retry + 1, Queue, options.Subscription.DeadLetterQueue);
            await _channel!.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false);
            metrics.Consumed(Queue, eventType, "dead_letter", sw.Elapsed.TotalMilliseconds);
            return;
        }

        // requeue повернув би повідомлення БЕЗ змін — тому перепублікуємо копію з x-retry-count + 1, а оригінал підтверджуємо
        var headers = props.Headers is null ? new Dictionary<string, object?>() : new Dictionary<string, object?>(props.Headers);
        headers[EventHeaders.RetryCount] = retry + 1;
        var retryProps = new BasicProperties(props) { Headers = headers };

        await Task.Delay(TimeSpan.FromMilliseconds(500 * (retry + 1)));     // невелика пауза перед повтором
        await _channel!.BasicPublishAsync(exchange: "", routingKey: Queue, mandatory: false, retryProps, ea.Body);
        await _channel.BasicAckAsync(ea.DeliveryTag, multiple: false);
        metrics.Consumed(Queue, eventType, "retry", sw.Elapsed.TotalMilliseconds);
        logger.LogWarning(ex, "{EventType} message {MessageId} failed in {Queue}: {Reason}. Retry {Attempt}/{MaxRetries}",
            eventType, props.MessageId, Queue, ex.Message, retry + 1, options.MaxRetries);
    }
}
