using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using RabbitMQ.Client;

namespace Platform.EventBus;

public static class EventBusExtensions
{
    /// <summary>Ім'я ресурсу RabbitMQ в AppHost = ім'я рядка підключення (ConnectionStrings:messaging).</summary>
    public const string ConnectionName = "messaging";

    /// <summary>
    /// Підключення через Aspire.RabbitMQ.Client: AddRabbitMQClient("messaging") реєструє singleton IConnection
    /// (RabbitMQ.Client 7.x) з health check і телеметрією; плюс publisher і метрики шини.
    /// </summary>
    public static IHostApplicationBuilder AddEventBus(this IHostApplicationBuilder builder)
    {
        builder.Services.AddSingleton<EventBusMetrics>();
        if (string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString(ConnectionName)))
        {
            // запуск без Aspire / у тестах: подій немає, сервіс працює як раніше
            builder.Services.AddSingleton<IEventPublisher, NullEventPublisher>();
            return builder;
        }
        builder.AddRabbitMQClient(ConnectionName);
        // health check, який реєструє Aspire ("RabbitMQ.Client"), — у /health/ready з тегом messaging; недоступний брокер
        // дає Degraded, а не Unhealthy: HTTP API сервісу працює й далі, події доставляться після відновлення
        builder.Services.PostConfigure<HealthCheckServiceOptions>(o =>
        {
            foreach (var check in o.Registrations.Where(r => r.Name.StartsWith("RabbitMQ", StringComparison.Ordinal)))
            {
                check.FailureStatus = HealthStatus.Degraded;
                check.Tags.Add("messaging");
                check.Tags.Add("ready");
            }
        });
        builder.Services.AddSingleton<EventBusEnabled>();
        builder.Services.AddSingleton<IEventPublisher, RabbitMqEventPublisher>();
        return builder;
    }

    /// <summary>Реєструє consumer (hosted service) для підписки і обробники подій (scoped).</summary>
    public static IServiceCollection AddEventConsumer(this IServiceCollection services, EventSubscription subscription,
                                                      Action<EventHandlerRegistry> configure, int maxRetries = 3)
    {
        var registry = new EventHandlerRegistry();
        configure(registry);
        if (!services.Any(d => d.ServiceType == typeof(EventBusEnabled))) return services;   // без брокера — без consumer
        var options = new ConsumerOptions(subscription, registry) { MaxRetries = maxRetries };
        services.AddHostedService(sp => new EventConsumerService(
            sp.GetRequiredService<IConnection>(), sp.GetRequiredService<IServiceScopeFactory>(), options,
            sp.GetRequiredService<EventBusMetrics>(), sp.GetRequiredService<ILogger<EventConsumerService>>()));
        return services;
    }
}

/// <summary>Маркер: шину підключено до RabbitMQ (є ConnectionStrings:messaging).</summary>
internal sealed class EventBusEnabled;

/// <summary>Publisher без брокера (запуск без Aspire, тести): лише логує, що подія не відправлена.</summary>
public sealed class NullEventPublisher(Microsoft.Extensions.Logging.ILogger<NullEventPublisher> logger) : IEventPublisher
{
    public Task PublishAsync<T>(T @event, string exchange, string routingKey, CancellationToken ct = default) where T : IntegrationEvent
    {
        logger.LogWarning("Event bus is not configured (ConnectionStrings:messaging): {EventType} {EventId} was not published",
            typeof(T).Name, @event.EventId);
        return Task.CompletedTask;
    }
}
