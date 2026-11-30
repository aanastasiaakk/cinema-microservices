using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.EventBus;
using RabbitMQ.Client;

namespace Platform.Tests;

public sealed record TestPriceChangedEvent(long ShowtimeId, decimal Price) : IntegrationEvent;

/// <summary>Модульні тести контрактів шини (без брокера).</summary>
public class EventBusContractTests
{
    [Fact]
    public void Event_is_immutable_record_with_id_time_and_schema_version()
    {
        var e = new TestPriceChangedEvent(7, 150m) { CorrelationId = "corr-1" };

        Assert.NotEqual(Guid.Empty, e.EventId);
        Assert.Equal(DateTimeKind.Utc, e.OccurredAt.Kind);
        Assert.Equal(1, e.SchemaVersion);
        var setter = typeof(TestPriceChangedEvent).GetProperty(nameof(IntegrationEvent.EventId))!.SetMethod!;
        Assert.Contains(setter.ReturnParameter.GetRequiredCustomModifiers(),
            m => m.FullName == "System.Runtime.CompilerServices.IsExternalInit");   // init-only: незмінна після створення   // init-only, не set
    }

    [Fact]
    public void Json_is_camelCase_and_round_trips()
    {
        var e = new TestPriceChangedEvent(7, 150.50m) { CorrelationId = "corr-1" };
        var json = JsonSerializer.Serialize(e, EventBusJson.Options);

        Assert.Contains("\"showtimeId\":7", json);
        Assert.Contains("\"eventId\":", json);
        Assert.Contains("\"correlationId\":\"corr-1\"", json);
        Assert.Equal(e, JsonSerializer.Deserialize<TestPriceChangedEvent>(json, EventBusJson.Options));
    }

    [Fact]
    public void Topology_names_dead_letter_exchange_and_queue_per_subscription()
    {
        var s = new EventSubscription("bookings.catalog-sync", EventTopology.CatalogExchange, ["showtime.*"]);
        Assert.Equal("bookings.catalog-sync.dlq", s.DeadLetterQueue);
        Assert.Equal("catalog-events.dlx", EventTopology.DeadLetterExchange(s.Exchange));
    }
}

/// <summary>
/// Інтеграційні тести з СПРАВЖНІМ RabbitMQ (запускаються, якщо задано RABBITMQ_TEST = amqp://user:pass@host:port).
/// Кожен тест — власні exchange і черги (видаляються в кінці).
/// </summary>
public sealed class EventBusIntegrationTests : IAsyncLifetime
{
    private static readonly string? Uri = Environment.GetEnvironmentVariable("RABBITMQ_TEST");
    private readonly string _suffix = Guid.NewGuid().ToString("N")[..8];
    private IConnection? _connection;
    private EventSubscription Subscription => new($"test.sync-{_suffix}", $"test-events-{_suffix}", ["showtime.*"]);

    public async Task InitializeAsync()
    {
        if (Uri is not null) _connection = await new ConnectionFactory { Uri = new Uri(Uri) }.CreateConnectionAsync();
    }

    public async Task DisposeAsync()
    {
        if (_connection is null) return;
        await using (var ch = await _connection.CreateChannelAsync())
        {
            await ch.QueueDeleteAsync(Subscription.Queue);
            await ch.QueueDeleteAsync(Subscription.DeadLetterQueue);
            await ch.ExchangeDeleteAsync(Subscription.Exchange);
            await ch.ExchangeDeleteAsync(EventTopology.DeadLetterExchange(Subscription.Exchange));
        }
        await _connection.DisposeAsync();
    }

    /// <summary>Обробник, що записує отримані події і за потреби кидає помилку.</summary>
    private sealed class RecordingHandler(Recorder recorder) : IIntegrationEventHandler<TestPriceChangedEvent>
    {
        public Task HandleAsync(TestPriceChangedEvent e, CancellationToken ct)
        {
            recorder.Calls.Add((e, Activity.Current?.TraceId.ToString()));
            if (recorder.FailWith is { } ex) throw ex;
            return Task.CompletedTask;
        }
    }

    private sealed class Recorder
    {
        public readonly ConcurrentBag<(TestPriceChangedEvent Event, string? TraceId)> Calls = [];
        public Exception? FailWith;
    }

    private async Task<(EventConsumerService Consumer, Recorder Recorder, RabbitMqEventPublisher Publisher)> StartAsync(int maxRetries = 2)
    {
        var recorder = new Recorder();
        var sp = new ServiceCollection().AddSingleton(recorder).AddScoped<RecordingHandler>().AddMetrics().BuildServiceProvider();
        var metrics = new EventBusMetrics(sp.GetRequiredService<IMeterFactory>());
        var registry = new EventHandlerRegistry().On<TestPriceChangedEvent, RecordingHandler>();
        var consumer = new EventConsumerService(_connection!, sp.GetRequiredService<IServiceScopeFactory>(),
            new ConsumerOptions(Subscription, registry) { MaxRetries = maxRetries }, metrics, NullLogger<EventConsumerService>.Instance);
        await consumer.StartAsync(CancellationToken.None);
        await WaitUntilAsync(async () => await QueueExistsAsync(Subscription.Queue));
        return (consumer, recorder, new RabbitMqEventPublisher(_connection!, metrics, NullLogger<RabbitMqEventPublisher>.Instance));
    }

    [RabbitFact]
    public async Task Published_event_is_consumed_with_same_id_correlation_and_trace()
    {
        using var listener = ListenToMessaging();
        var (consumer, recorder, publisher) = await StartAsync();
        var e = new TestPriceChangedEvent(1, 199m) { CorrelationId = "corr-it-1" };

        using (var http = new ActivitySource("test.http").StartActivity("HTTP PUT /price", ActivityKind.Server))
        {
            await publisher.PublishAsync(e, Subscription.Exchange, "showtime.changed");
            await WaitUntilAsync(() => Task.FromResult(!recorder.Calls.IsEmpty));
            var (received, traceId) = Assert.Single(recorder.Calls);
            Assert.Equal(e, received);                                  // EventId, CorrelationId, дані
            Assert.Equal(http!.TraceId.ToString(), traceId);            // traceparent пройшов через брокер
        }
        await WaitUntilAsync(async () => await MessageCountAsync(Subscription.Queue) == 0);   // ack
        Assert.Equal(0u, await MessageCountAsync(Subscription.DeadLetterQueue));
        await consumer.StopAsync(CancellationToken.None);
    }

    [RabbitFact]
    public async Task Malformed_json_goes_to_dlq_without_retries()
    {
        var (consumer, recorder, _) = await StartAsync();
        await using var ch = await _connection!.CreateChannelAsync();
        await ch.BasicPublishAsync(Subscription.Exchange, "showtime.changed", false,
            new BasicProperties { Type = nameof(TestPriceChangedEvent), MessageId = "broken-1", Persistent = true },
            Encoding.UTF8.GetBytes("{ not json"));

        await WaitUntilAsync(async () => await MessageCountAsync(Subscription.DeadLetterQueue) == 1);
        Assert.Empty(recorder.Calls);
        await consumer.StopAsync(CancellationToken.None);
    }

    [RabbitFact]
    public async Task Newer_schema_version_goes_to_dlq()
    {
        var (consumer, recorder, publisher) = await StartAsync();
        await publisher.PublishAsync(new TestPriceChangedEvent(1, 1m) { SchemaVersion = 2 }, Subscription.Exchange, "showtime.changed");

        await WaitUntilAsync(async () => await MessageCountAsync(Subscription.DeadLetterQueue) == 1);
        Assert.Empty(recorder.Calls);
        await consumer.StopAsync(CancellationToken.None);
    }

    [RabbitFact]
    public async Task Transient_failure_is_retried_with_counter_then_dead_lettered()
    {
        var (consumer, recorder, publisher) = await StartAsync(maxRetries: 2);
        recorder.FailWith = new TimeoutException("database timeout");
        await publisher.PublishAsync(new TestPriceChangedEvent(3, 120m), Subscription.Exchange, "showtime.changed");

        await WaitUntilAsync(async () => await MessageCountAsync(Subscription.DeadLetterQueue) == 1, seconds: 20);
        Assert.Equal(3, recorder.Calls.Count);                           // 1 спроба + 2 повтори
        await consumer.StopAsync(CancellationToken.None);

        await using var ch = await _connection!.CreateChannelAsync();
        var dead = await ch.BasicGetAsync(Subscription.DeadLetterQueue, autoAck: true);
        Assert.Equal("2", TracePropagation.ReadHeader(dead!.BasicProperties, EventHeaders.RetryCount));
    }

    [RabbitFact]
    public async Task Messages_published_while_consumer_is_down_are_processed_after_restart()
    {
        var (consumer, recorder, publisher) = await StartAsync();
        await consumer.StopAsync(CancellationToken.None);                // «сервіс зупинено»

        for (var i = 1; i <= 3; i++)
            await publisher.PublishAsync(new TestPriceChangedEvent(i, 100m + i), Subscription.Exchange, "showtime.changed");
        Assert.Equal(3u, await MessageCountAsync(Subscription.Queue));  // durable-черга зберігає події

        var (restarted, recorder2, _) = await StartAsync();
        await WaitUntilAsync(() => Task.FromResult(recorder2.Calls.Count == 3));
        Assert.Empty(recorder.Calls);
        await restarted.StopAsync(CancellationToken.None);
    }

    // ---------- helpers ----------
    private async Task<bool> QueueExistsAsync(string queue)
    {
        try { await MessageCountAsync(queue); return true; }
        catch { return false; }
    }

    private async Task<uint> MessageCountAsync(string queue)
    {
        await using var ch = await _connection!.CreateChannelAsync();
        return (await ch.QueueDeclarePassiveAsync(queue)).MessageCount;
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition, int seconds = 10)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!await condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Condition was not met in time");
            await Task.Delay(100);
        }
    }

    private static ActivityListener ListenToMessaging()
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name is TracePropagation.SourceName or "test.http",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }
}

public sealed class RabbitFactAttribute : FactAttribute
{
    public RabbitFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("RABBITMQ_TEST")))
            Skip = "Set RABBITMQ_TEST=amqp://user:pass@localhost:port to run RabbitMQ integration tests";
    }
}
