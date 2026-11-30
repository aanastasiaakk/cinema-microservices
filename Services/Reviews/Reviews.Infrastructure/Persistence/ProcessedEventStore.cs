using MongoDB.Bson;
using MongoDB.Driver;
using Reviews.Application.Common.Interfaces;

namespace Reviews.Infrastructure.Persistence;

/// <summary>
/// Колекція processedEvents: { _id, eventId (UUID, унікальний індекс ux_processed_events_event_id), eventType, occurredAt, processedAt }.
/// Унікальний індекс створює IndexCreationService при старті.
/// </summary>
public sealed class ProcessedEventStore(MongoDbContext context) : IProcessedEventStore
{
    private IMongoCollection<BsonDocument> Collection => context.ProcessedEvents;

    public Task<bool> IsProcessedAsync(Guid eventId, CancellationToken ct = default) =>
        Collection.Find(Builders<BsonDocument>.Filter.Eq("eventId", new BsonBinaryData(eventId, GuidRepresentation.Standard))).AnyAsync(ct);

    public async Task<bool> TryMarkProcessedAsync(Guid eventId, string eventType, DateTime occurredAt, CancellationToken ct = default)
    {
        try
        {
            await Collection.InsertOneAsync(new BsonDocument
            {
                { "eventId", new BsonBinaryData(eventId, GuidRepresentation.Standard) },
                { "eventType", eventType },
                { "occurredAt", occurredAt },
                { "processedAt", DateTime.UtcNow }
            }, cancellationToken: ct);
            return true;
        }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            return false;
        }
    }
}
