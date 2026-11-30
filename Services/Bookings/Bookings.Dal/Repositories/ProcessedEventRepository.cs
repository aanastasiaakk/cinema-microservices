using Bookings.Dal.Infrastructure;
using Bookings.Dal.Interfaces;
using Dapper;
using Microsoft.Data.SqlClient;

namespace Bookings.Dal.Repositories;

/// <summary>
/// Журнал оброблених подій (dbo.ProcessedEvents, міграція 001). Працює в поточній транзакції Unit of Work,
/// тому запис EventId і зміна копії даних фіксуються або відкочуються РАЗОМ.
/// </summary>
public sealed class ProcessedEventRepository(SqlConnection connection, Func<SqlTransaction?> currentTransaction)
    : RepositoryBase(connection, currentTransaction), IProcessedEventRepository
{
    private const int UniqueKeyViolation = 2627;

    public async Task<bool> TryAddAsync(Guid eventId, string eventType, string queue, DateTime occurredAt, CancellationToken ct = default)
    {
        // UPDLOCK, HOLDLOCK: паралельний споживач з тим самим EventId чекає на нашу транзакцію,
        // а потім бачить запис і пропускає подію. PK — остання лінія захисту (2627 → дублікат).
        const string sql = @"
            INSERT INTO dbo.ProcessedEvents (EventId, EventType, Queue, OccurredAt)
            SELECT @EventId, @EventType, @Queue, @OccurredAt
            WHERE NOT EXISTS (SELECT 1 FROM dbo.ProcessedEvents WITH (UPDLOCK, HOLDLOCK) WHERE EventId = @EventId)";
        await EnsureOpenAsync(ct);
        try
        {
            var inserted = await Connection.ExecuteAsync(new CommandDefinition(sql,
                new { EventId = eventId, EventType = eventType, Queue = queue, OccurredAt = occurredAt },
                Transaction, CommandTimeoutSeconds, cancellationToken: ct));
            return inserted == 1;
        }
        catch (SqlException ex) when (ex.Number == UniqueKeyViolation)
        {
            return false;
        }
    }

    public async Task<bool> ExistsAsync(Guid eventId, CancellationToken ct = default)
    {
        await EnsureOpenAsync(ct);
        return await Connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.ProcessedEvents WHERE EventId = @EventId) THEN 1 ELSE 0 END AS BIT)",
            new { EventId = eventId }, Transaction, CommandTimeoutSeconds, cancellationToken: ct));
    }
}
