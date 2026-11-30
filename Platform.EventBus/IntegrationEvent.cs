using System.Text.Json;
using System.Text.Json.Serialization;

namespace Platform.EventBus;

/// <summary>
/// Базова інтеграційна подія: НЕЗМІННИЙ record з EventId (ідемпотентність споживачів), OccurredAt (захист від
/// застосування старішої події поверх новішої) і CorrelationId (бізнес-трасування з Лаб. 05).
/// Назви конкретних подій — у минулому часі (MovieRenamed, ShowtimePriceChanged…), дані самодостатні:
/// споживачу не треба звертатися до сервісу-власника по додаткові поля.
/// </summary>
public abstract record IntegrationEvent
{
    public Guid EventId { get; init; } = Guid.NewGuid();
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
    public string? CorrelationId { get; init; }
    /// <summary>Версія схеми: нові поля лише додаються, наявні не перейменовуються й не видаляються.</summary>
    public int SchemaVersion { get; init; } = 1;
}

/// <summary>Єдиний формат повідомлень для publisher і consumer: System.Text.Json, camelCase, enum рядками.</summary>
public static class EventBusJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
}

/// <summary>Заголовки повідомлень RabbitMQ.</summary>
public static class EventHeaders
{
    public const string CorrelationId = "x-correlation-id";
    public const string RetryCount = "x-retry-count";
    public const string SchemaVersion = "x-schema-version";
    public const string OccurredAt = "x-occurred-at";
}

/// <summary>Постійна помилка (некоректні бізнес-дані, несумісна версія): повтор не допоможе → одразу DLQ.</summary>
public sealed class PermanentEventException(string message, Exception? inner = null) : Exception(message, inner);
