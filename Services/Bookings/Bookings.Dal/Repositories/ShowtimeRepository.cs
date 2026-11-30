using Bookings.Dal.Infrastructure;
using Bookings.Dal.Interfaces;
using Bookings.Domain.Models;
using Dapper;
using Microsoft.Data.SqlClient;

namespace Bookings.Dal.Repositories;

/// <summary>
/// Локальна копія сеансів з Каталогу — ADO.NET + Dapper.
/// Записи виконують лише обробники подій Каталогу (Лаб. 08: ShowtimeScheduled/Changed, MovieRenamed);
/// API сервісу Booking сеанси лише читає.
/// </summary>
public sealed class ShowtimeRepository : BaseDapperRepository<Showtime>, IShowtimeRepository
{
    public ShowtimeRepository(SqlConnection connection, Func<SqlTransaction?> currentTransaction)
        : base(connection, currentTransaction, "dbo.Showtimes", hasSoftDelete: false) { }

    // Id не IDENTITY — це Id з CinemaCatalog
    protected override string InsertSql => @"
        INSERT INTO dbo.Showtimes (Id, MovieId, MovieTitle, HallName, StartsAt, BasePrice, Capacity)
        OUTPUT INSERTED.Id
        VALUES (@Id, @MovieId, @MovieTitle, @HallName, @StartsAt, @BasePrice, @Capacity)";

    protected override string UpdateSql => @"
        UPDATE dbo.Showtimes
        SET MovieTitle = @MovieTitle, HallName = @HallName, StartsAt = @StartsAt,
            BasePrice = @BasePrice, Capacity = @Capacity, SyncedAt = SYSUTCDATETIME()
        WHERE Id = @Id";

    protected override string DefaultOrderBy => "StartsAt, Id";

    public Task<IReadOnlyList<Showtime>> GetUpcomingAsync(DateTime from, DateTime to, CancellationToken ct = default) =>
        SqlErrorMapper.RunAsync<IReadOnlyList<Showtime>>(async () =>
        {
            // IX_Showtimes_StartsAt з Лаб. 01
            const string sql = @"
                SELECT Id, MovieId, MovieTitle, HallName, StartsAt, BasePrice, Capacity, SyncedAt, IsCancelled
                FROM dbo.Showtimes
                WHERE StartsAt >= @From AND StartsAt < @To AND IsCancelled = 0
                ORDER BY StartsAt";
            await EnsureOpenAsync(ct);
            var rows = await Connection.QueryAsync<Showtime>(Command(sql, new { From = from, To = to }, ct));
            return rows.AsList();
        });

    public Task<IReadOnlyList<(byte Row, byte Seat)>> GetTakenSeatsAsync(long showtimeId, CancellationToken ct = default) =>
        SqlErrorMapper.RunAsync<IReadOnlyList<(byte Row, byte Seat)>>(async () =>
        {
            // IX_Tickets_Showtime_Seat з Лаб. 01
            const string sql = @"
                SELECT t.SeatRow, t.SeatNumber
                FROM dbo.Tickets t
                JOIN dbo.Bookings b ON b.Id = t.BookingId
                WHERE t.ShowtimeId = @ShowtimeId AND b.Status <> N'Cancelled' AND b.IsDeleted = 0
                ORDER BY t.SeatRow, t.SeatNumber";
            await EnsureOpenAsync(ct);
            var rows = await Connection.QueryAsync<(byte, byte)>(Command(sql, new { ShowtimeId = showtimeId }, ct));
            return rows.AsList();
        });

    public Task<bool> UpsertFromCatalogAsync(Showtime s, DateTime occurredAt, CancellationToken ct = default) =>
        SqlErrorMapper.RunAsync(async () =>
        {
            // Один пакет у транзакції обробника: UPDLOCK/HOLDLOCK блокує рядок (або діапазон ключа, якщо рядка ще немає),
            // тож дві паралельні події одного сеансу не вставлять його двічі.
            // SyncedAt = OccurredAt застосованої події: старіша подія, що прийшла пізніше, нічого не перезапише.
            const string sql = @"
                IF EXISTS (SELECT 1 FROM dbo.Showtimes WITH (UPDLOCK, HOLDLOCK) WHERE Id = @Id)
                    UPDATE dbo.Showtimes
                    SET MovieId = @MovieId, MovieTitle = @MovieTitle, HallName = @HallName, StartsAt = @StartsAt,
                        BasePrice = @BasePrice, Capacity = @Capacity, IsCancelled = @IsCancelled, SyncedAt = @OccurredAt
                    WHERE Id = @Id AND SyncedAt < @OccurredAt;
                ELSE
                    INSERT INTO dbo.Showtimes (Id, MovieId, MovieTitle, HallName, StartsAt, BasePrice, Capacity, IsCancelled, SyncedAt)
                    VALUES (@Id, @MovieId, @MovieTitle, @HallName, @StartsAt, @BasePrice, @Capacity, @IsCancelled, @OccurredAt);";
            await EnsureOpenAsync(ct);
            var affected = await Connection.ExecuteAsync(Command(sql, new
            {
                s.Id, s.MovieId, s.MovieTitle, s.HallName, s.StartsAt, s.BasePrice, s.Capacity, s.IsCancelled,
                OccurredAt = ToSqlPrecision(occurredAt)
            }, ct));
            return affected == 1;
        });

    public Task<int> RenameMovieAsync(long movieId, string newTitle, DateTime occurredAt, CancellationToken ct = default) =>
        SqlErrorMapper.RunAsync(async () =>
        {
            const string sql = @"
                UPDATE dbo.Showtimes
                SET MovieTitle = @NewTitle, SyncedAt = @OccurredAt
                WHERE MovieId = @MovieId AND SyncedAt < @OccurredAt";
            await EnsureOpenAsync(ct);
            return await Connection.ExecuteAsync(Command(sql,
                new { MovieId = movieId, NewTitle = newTitle, OccurredAt = ToSqlPrecision(occurredAt) }, ct));
        });

    /// <summary>SyncedAt — DATETIME2(3): обрізаємо до мілісекунд, щоб порівняння «новіша/старіша» було точним.</summary>
    private static DateTime ToSqlPrecision(DateTime value) =>
        new(value.Ticks - value.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
}
