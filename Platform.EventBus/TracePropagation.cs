using System.Diagnostics;
using System.Text;
using OpenTelemetry;
using OpenTelemetry.Context.Propagation;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Platform.EventBus;

/// <summary>
/// Передача контексту трасування через брокер: під час публікації W3C traceparent (і baggage) записується
/// в заголовки повідомлення пропагатором OpenTelemetry; у споживачі контекст витягується, і стартує Activity
/// типу Consumer як нащадок — тож у Dashboard один trace: HTTP → publish → process → БД.
/// ActivitySource "Platform.Messaging" підписаний у ServiceDefaults (AddSource).
/// </summary>
public static class TracePropagation
{
    public const string SourceName = "Platform.Messaging";
    public static readonly ActivitySource Source = new(SourceName);
    // Явний W3C-пропагатор (traceparent/tracestate + baggage), а не Propagators.DefaultTextMapPropagator:
    // той стає W3C лише після ініціалізації OpenTelemetry SDK, а без нього (тести, запуск без OTel) — no-op.
    private static readonly TextMapPropagator Propagator =
        new CompositeTextMapPropagator([new TraceContextPropagator(), new BaggagePropagator()]);

    public static Activity? StartPublishActivity(string exchange, string routingKey, IntegrationEvent @event, string eventType)
    {
        var activity = Source.StartActivity($"{exchange} publish", ActivityKind.Producer);
        if (activity is null) return null;
        activity.SetTag("messaging.system", "rabbitmq");
        activity.SetTag("messaging.operation.type", "publish");
        activity.SetTag("messaging.destination.name", exchange);
        activity.SetTag("messaging.rabbitmq.destination.routing_key", routingKey);
        activity.SetTag("messaging.message.id", @event.EventId.ToString());
        activity.SetTag("event.type", eventType);
        if (@event.CorrelationId is not null) activity.SetTag("correlation.id", @event.CorrelationId);
        return activity;
    }

    public static void Inject(IDictionary<string, object?> headers)
    {
        if (Activity.Current is not { } activity) return;
        Propagator.Inject(new PropagationContext(activity.Context, Baggage.Current), headers,
            static (h, key, value) => h[key] = value);
    }

    public static Activity? StartConsumerActivity(BasicDeliverEventArgs ea, string queue)
    {
        var parent = Propagator.Extract(default, ea.BasicProperties.Headers, static (headers, key) =>
            headers is not null && headers.TryGetValue(key, out var v)
                ? [v is byte[] bytes ? Encoding.UTF8.GetString(bytes) : v?.ToString() ?? ""]
                : []);
        Baggage.Current = parent.Baggage;

        var activity = Source.StartActivity($"{queue} process", ActivityKind.Consumer, parent.ActivityContext);
        if (activity is null) return null;
        activity.SetTag("messaging.system", "rabbitmq");
        activity.SetTag("messaging.operation.type", "process");
        activity.SetTag("messaging.destination.name", queue);
        activity.SetTag("messaging.rabbitmq.destination.routing_key", ea.RoutingKey);
        activity.SetTag("messaging.message.id", ea.BasicProperties.MessageId);
        activity.SetTag("event.type", ea.BasicProperties.Type);
        return activity;
    }

    public static string? ReadHeader(IReadOnlyBasicProperties props, string name) =>
        props.Headers is not null && props.Headers.TryGetValue(name, out var v)
            ? v is byte[] bytes ? Encoding.UTF8.GetString(bytes) : v?.ToString()
            : null;
}
