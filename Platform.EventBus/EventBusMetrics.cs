using System.Diagnostics.Metrics;

namespace Platform.EventBus;

/// <summary>Meter "Platform.Messaging": опубліковані й оброблені події з результатом (ack, duplicate, retry, dead_letter).</summary>
public sealed class EventBusMetrics
{
    public const string MeterName = "Platform.Messaging";
    private readonly Counter<long> _published;
    private readonly Counter<long> _consumed;
    private readonly Histogram<double> _processing;

    public EventBusMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);
        _published = meter.CreateCounter<long>("messaging.published", unit: "{message}", description: "Published integration events");
        _consumed = meter.CreateCounter<long>("messaging.consumed", unit: "{message}", description: "Consumed messages by outcome");
        _processing = meter.CreateHistogram<double>("messaging.process.duration", unit: "ms", description: "Message processing duration");
    }

    public void Published(string eventType) => _published.Add(1, new KeyValuePair<string, object?>("event.type", eventType));

    public void Consumed(string queue, string eventType, string outcome, double elapsedMs)
    {
        KeyValuePair<string, object?>[] tags = [new("messaging.destination.name", queue), new("event.type", eventType), new("outcome", outcome)];
        _consumed.Add(1, tags);
        _processing.Record(elapsedMs, tags);
    }
}
