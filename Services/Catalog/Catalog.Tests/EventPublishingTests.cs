using Catalog.Bll.Caching;
using Catalog.Bll.Events;
using Catalog.Bll.Services;
using Catalog.Dal.Interfaces;
using Catalog.Domain.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Catalog.Tests;

/// <summary>Лаб. 08: подія публікується ЛИШЕ після успішного SaveChanges; збій БД — події немає.</summary>
public class EventPublishingTests
{
    private sealed class Setup
    {
        public readonly List<string> Calls = [];
        public readonly Mock<IUnitOfWork> Uow = new();
        public readonly Mock<ICatalogEventPublisher> Events = new();
        public readonly Movie Movie = new("Довбуш", 2023, 120, "12+", 150m);
        public readonly Showtime Showtime;

        public Setup(bool saveFails = false)
        {
            Showtime = new Showtime(Movie, 1, DateTime.UtcNow.AddDays(3), 150m, "uk", DateTime.UtcNow);
            var showtimes = new Mock<IShowtimeRepository>();
            showtimes.Setup(r => r.GetByIdAsync(It.IsAny<long>(), It.IsAny<CancellationToken>())).ReturnsAsync(Showtime);
            var movies = new Mock<IMovieRepository>();
            movies.Setup(r => r.GetByIdAsync(It.IsAny<long>(), It.IsAny<CancellationToken>())).ReturnsAsync(Movie);
            var halls = new Mock<IHallRepository>();
            halls.Setup(r => r.GetByIdAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync(new Hall("Зал 1", 10, 12, "2D"));
            Uow.SetupGet(u => u.Showtimes).Returns(showtimes.Object);
            Uow.SetupGet(u => u.Movies).Returns(movies.Object);
            Uow.SetupGet(u => u.Halls).Returns(halls.Object);
            var save = Uow.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>())).Callback(() => Calls.Add("save"));
            if (saveFails) save.ThrowsAsync(new TimeoutException("SQL timeout"));
            else save.ReturnsAsync(1);
            Events.Setup(e => e.ShowtimeChangedAsync(It.IsAny<ShowtimeSnapshot>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                  .Callback(() => Calls.Add("publish")).Returns(Task.CompletedTask);
        }

        public ShowtimeService Service() => new(Uow.Object, null!, Mock.Of<ITwoLevelCache>(), TimeProvider.System, Events.Object,
            NullLogger<ShowtimeService>.Instance);
    }

    [Fact]
    public async Task Price_change_is_published_after_save_with_full_snapshot()
    {
        var s = new Setup();
        await s.Service().ChangePriceAsync(1, 180m, default);

        Assert.Equal(["save", "publish"], s.Calls);
        s.Events.Verify(e => e.ShowtimeChangedAsync(
            It.Is<ShowtimeSnapshot>(x => x.Price == 180m && x.MovieTitle == "Довбуш" && x.HallName == "Зал 1" && x.Capacity == 120),
            "price", It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task Failed_save_publishes_nothing()
    {
        var s = new Setup(saveFails: true);
        await Assert.ThrowsAsync<TimeoutException>(() => s.Service().ChangePriceAsync(1, 180m, default));

        Assert.Equal(["save"], s.Calls);
        s.Events.VerifyNoOtherCalls();
    }
}
