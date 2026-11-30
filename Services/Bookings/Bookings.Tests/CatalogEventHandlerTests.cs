using System.Data;
using Bookings.Api.IntegrationEvents;
using Bookings.Dal;
using Bookings.Dal.Infrastructure;
using Bookings.Dal.Interfaces;
using Bookings.Domain.Models;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Bookings.Tests;

/// <summary>Лаб. 08: обробники подій Каталогу без БД (мок Unit of Work).</summary>
public class CatalogEventHandlerTests
{
    private static ShowtimeChangedIntegrationEvent PriceChanged(decimal price = 210m) =>
        new(1, 1, "Довбуш", "Зал 1", 120, new DateTime(2027, 1, 10, 18, 0, 0, DateTimeKind.Utc), price, false, "price");

    private static (TestHelpers.UowMocks Mocks, Mock<IProcessedEventRepository> Processed) Mocks(bool alreadyProcessed)
    {
        var m = new TestHelpers.UowMocks();
        var processed = new Mock<IProcessedEventRepository>();
        processed.Setup(p => p.TryAddAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                 .ReturnsAsync(!alreadyProcessed);
        m.Uow.SetupGet(u => u.ProcessedEvents).Returns(processed.Object);
        m.Showtimes.Setup(s => s.UpsertFromCatalogAsync(It.IsAny<Showtime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                   .ReturnsAsync(true);
        return (m, processed);
    }

    [Fact]
    public async Task New_event_updates_copy_and_records_event_id_in_one_transaction()
    {
        var (m, processed) = Mocks(alreadyProcessed: false);
        var e = PriceChanged();

        await new ShowtimeChangedHandler(m.Uow.Object, NullLogger<ShowtimeChangedHandler>.Instance).HandleAsync(e, default);

        m.Uow.Verify(u => u.BeginTransactionAsync(IsolationLevel.ReadCommitted, It.IsAny<CancellationToken>()), Times.Once);
        processed.Verify(p => p.TryAddAsync(e.EventId, nameof(ShowtimeChangedIntegrationEvent), "bookings.catalog-sync", e.OccurredAt, It.IsAny<CancellationToken>()));
        m.Showtimes.Verify(s => s.UpsertFromCatalogAsync(It.Is<Showtime>(x => x.Id == 1 && x.BasePrice == 210m), e.OccurredAt, It.IsAny<CancellationToken>()));
        m.Uow.Verify(u => u.CommitAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Duplicate_event_is_skipped_without_changes()
    {
        var (m, _) = Mocks(alreadyProcessed: true);

        await new ShowtimeChangedHandler(m.Uow.Object, NullLogger<ShowtimeChangedHandler>.Instance).HandleAsync(PriceChanged(), default);

        m.Showtimes.Verify(s => s.UpsertFromCatalogAsync(It.IsAny<Showtime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
        m.Uow.Verify(u => u.CommitAsync(It.IsAny<CancellationToken>()), Times.Never);
        m.Uow.Verify(u => u.RollbackAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Failure_rolls_back_so_event_id_is_not_recorded_and_retry_is_possible()
    {
        var (m, _) = Mocks(alreadyProcessed: false);
        m.Showtimes.Setup(s => s.RenameMovieAsync(It.IsAny<long>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                   .ThrowsAsync(new TimeoutException("db timeout"));

        await Assert.ThrowsAsync<TimeoutException>(() =>
            new MovieRenamedHandler(m.Uow.Object, NullLogger<MovieRenamedHandler>.Instance)
                .HandleAsync(new MovieRenamedIntegrationEvent(1, 2024, "Довбуш", "Довбуш (2024)"), default));

        m.Uow.Verify(u => u.RollbackAsync(It.IsAny<CancellationToken>()), Times.Once);
        m.Uow.Verify(u => u.CommitAsync(It.IsAny<CancellationToken>()), Times.Never);
    }
}

/// <summary>Лаб. 08: обробники проти справжньої БД (BOOKINGS_TEST_DB): копія оновлюється, квитки — ні; дублікат і стара подія пропускаються.</summary>
public class CatalogEventHandlerIntegrationTests
{
    private static async Task<T> InUow<T>(Func<IUnitOfWork, Task<T>> action)
    {
        await using var uow = new UnitOfWork(TestDb.ConnectionString!);
        return await action(uow);
    }

    private static Task Handle(ShowtimeChangedIntegrationEvent e) =>
        InUow(async uow => { await new ShowtimeChangedHandler(uow, NullLogger<ShowtimeChangedHandler>.Instance).HandleAsync(e, default); return 0; });

    [DbFact]
    public async Task Price_change_updates_showtime_copy_but_not_sold_tickets_and_duplicate_is_skipped()
    {
        await MigrationRunner.ApplyAsync(TestDb.ConnectionString!, NullLogger.Instance);
        await using var db = new SqlConnection(TestDb.ConnectionString);
        // сеанс, на який уже продано квитки (seed Лаб. 01)
        var showtimeId = await db.ExecuteScalarAsync<long>("SELECT TOP 1 ShowtimeId FROM dbo.Tickets ORDER BY ShowtimeId");
        var original = (await InUow(u => u.Showtimes.GetByIdAsync(showtimeId)))!;
        var ticketsBefore = (await db.QueryAsync<decimal>("SELECT UnitPrice FROM dbo.Tickets WHERE ShowtimeId = @showtimeId ORDER BY BookingId, SeatRow, SeatNumber", new { showtimeId })).ToList();

        var change = new ShowtimeChangedIntegrationEvent(showtimeId, original.MovieId, original.MovieTitle, original.HallName, original.Capacity,
            original.StartsAt, original.BasePrice + 33m, false, "price");
        try
        {
            await Handle(change);
            await Handle(change);                                         // повторна доставка того самого EventId
            var updated = (await InUow(u => u.Showtimes.GetByIdAsync(showtimeId)))!;
            Assert.Equal(original.BasePrice + 33m, updated.BasePrice);
            Assert.Equal(1, await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.ProcessedEvents WHERE EventId = @EventId", new { change.EventId }));
            Assert.Equal(ticketsBefore, (await db.QueryAsync<decimal>("SELECT UnitPrice FROM dbo.Tickets WHERE ShowtimeId = @showtimeId ORDER BY BookingId, SeatRow, SeatNumber", new { showtimeId })).ToList());

            // старіша подія (out-of-order) не перезаписує новішу копію
            await Handle(change with { EventId = Guid.NewGuid(), Price = 1m, OccurredAt = change.OccurredAt.AddMinutes(-5) });
            Assert.Equal(original.BasePrice + 33m, (await InUow(u => u.Showtimes.GetByIdAsync(showtimeId)))!.BasePrice);
        }
        finally
        {
            // повернути seed-значення новішою подією
            await Handle(change with { EventId = Guid.NewGuid(), Price = original.BasePrice, OccurredAt = DateTime.UtcNow.AddSeconds(1) });
        }
    }
}
