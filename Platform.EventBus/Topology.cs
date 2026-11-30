using RabbitMQ.Client;

namespace Platform.EventBus;

/// <summary>Підписка сервісу: власна durable-черга, exchange-джерело і шаблони routing key.</summary>
public sealed record EventSubscription(string Queue, string Exchange, IReadOnlyList<string> RoutingKeys)
{
    public string DeadLetterQueue => Queue + ".dlq";
}

/// <summary>
/// Декларативна топологія, яку оголошує в коді при старті і publisher, і кожен consumer (повторне оголошення
/// з тими самими параметрами безпечне; змінювати параметри черг вручну в Management UI не можна):
///   catalog-events      — durable TOPIC exchange; routing key = "сутність.подія" (movie.renamed, showtime.scheduled…)
///   catalog-events.dlx  — durable DIRECT dead-letter exchange
///   {queue}             — durable черга сервісу-споживача (bookings.catalog-sync, reviews.catalog-sync)
///                         з x-dead-letter-exchange = dlx і x-dead-letter-routing-key = {queue}
///   {queue}.dlq         — DLQ, прив'язана до dlx за ключем {queue}: кожен сервіс бачить лише СВОЇ відхилені повідомлення
/// </summary>
public static class EventTopology
{
    public const string CatalogExchange = "catalog-events";

    public static string DeadLetterExchange(string exchange) => exchange + ".dlx";

    public static Task DeclareExchangeAsync(IChannel channel, string exchange, CancellationToken ct)
        => channel.ExchangeDeclareAsync(exchange, ExchangeType.Topic, durable: true, autoDelete: false, cancellationToken: ct);

    public static async Task DeclareSubscriptionAsync(IChannel channel, EventSubscription subscription, CancellationToken ct)
    {
        var dlx = DeadLetterExchange(subscription.Exchange);
        await DeclareExchangeAsync(channel, subscription.Exchange, ct);
        await channel.ExchangeDeclareAsync(dlx, ExchangeType.Direct, durable: true, autoDelete: false, cancellationToken: ct);

        await channel.QueueDeclareAsync(subscription.Queue, durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?>
            {
                ["x-dead-letter-exchange"] = dlx,
                ["x-dead-letter-routing-key"] = subscription.Queue
            }, cancellationToken: ct);
        foreach (var key in subscription.RoutingKeys)
            await channel.QueueBindAsync(subscription.Queue, subscription.Exchange, key, cancellationToken: ct);

        await channel.QueueDeclareAsync(subscription.DeadLetterQueue, durable: true, exclusive: false, autoDelete: false,
            cancellationToken: ct);
        await channel.QueueBindAsync(subscription.DeadLetterQueue, dlx, subscription.Queue, cancellationToken: ct);
    }
}
