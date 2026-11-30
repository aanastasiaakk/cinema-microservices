using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using Reviews.Application.Caching;
using Reviews.Application.Movies.Commands.SyncMovieTitle;
using Reviews.Domain.Entities;
using Reviews.Infrastructure.Persistence;
using Reviews.Infrastructure.Seeding;

namespace Reviews.Tests;

/// <summary>
/// Лаб. 08: подія MovieRenamed → нова назва в УСІХ відгуках і обговореннях фільму; дублікат (той самий EventId)
/// і старіша подія нічого не змінюють. Справжній MongoDB (REVIEWS_TEST_MONGO), тимчасова БД.
/// </summary>
public sealed class MovieTitleSyncTests : IAsyncLifetime
{
    private MongoDbContext _context = null!;
    private string _db = "";

    private sealed class NoCache : ICacheInvalidator { public void Invalidate(string key) { } }

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(MongoFactAttribute.ConnectionString)) return;
        _db = $"reviews_test_{Guid.NewGuid():N}";
        _context = new MongoDbContext(Options.Create(new MongoDbOptions { ConnectionString = MongoFactAttribute.ConnectionString!, DatabaseName = _db }));
        await new IndexCreationService(_context, Options.Create(new MongoDbOptions()), NullLogger<IndexCreationService>.Instance).CreateIndexesAsync();
        await new ReviewSeeder(_context).SeedAsync();
        await new DiscussionSeeder(_context).SeedAsync();
    }

    public async Task DisposeAsync()
    {
        if (!string.IsNullOrEmpty(_db)) await _context.Client.DropDatabaseAsync(_db);
    }

    private SyncMovieTitleCommandHandler Handler() => new(new ReviewRepository(_context), new DiscussionRepository(_context),
        new ProcessedEventStore(_context), new NoCache(), NullLogger<SyncMovieTitleCommandHandler>.Instance);

    [MongoFact]
    public async Task Rename_updates_all_documents_of_movie_once_and_ignores_duplicates_and_stale_events()
    {
        var movieId = (await _context.Reviews.Find(FilterDefinition<Review>.Empty).FirstAsync()).MovieId;
        var reviewsOfMovie = await _context.Reviews.CountDocumentsAsync(r => r.MovieId == movieId);
        var cmd = new SyncMovieTitleCommand(Guid.NewGuid(), movieId, "Нова назва", DateTime.UtcNow);

        var first = await Handler().Handle(cmd, default);
        var duplicate = await Handler().Handle(cmd, default);
        var stale = await Handler().Handle(cmd with { EventId = Guid.NewGuid(), NewTitle = "Стара назва", OccurredAt = cmd.OccurredAt.AddMinutes(-1) }, default);

        Assert.Equal(reviewsOfMovie, first.ReviewsUpdated);
        Assert.True(duplicate.Duplicate);
        Assert.Equal(0, stale.ReviewsUpdated + stale.DiscussionsUpdated);
        Assert.All(await _context.Reviews.Find(r => r.MovieId == movieId).ToListAsync(), r => Assert.Equal("Нова назва", r.MovieTitle));
        Assert.All(await _context.Discussions.Find(d => d.MovieId == movieId).ToListAsync(), d => Assert.Equal("Нова назва", d.MovieTitle));
        Assert.Equal(0, await _context.Reviews.CountDocumentsAsync(r => r.MovieId != movieId && r.MovieTitle == "Нова назва"));
        Assert.Equal(2, await _context.ProcessedEvents.CountDocumentsAsync(FilterDefinition<MongoDB.Bson.BsonDocument>.Empty));
    }

    [MongoFact]
    public async Task ProcessedEvents_has_unique_event_id()
    {
        var store = new ProcessedEventStore(_context);
        var id = Guid.NewGuid();
        Assert.True(await store.TryMarkProcessedAsync(id, "MovieRenamedIntegrationEvent", DateTime.UtcNow));
        Assert.False(await store.TryMarkProcessedAsync(id, "MovieRenamedIntegrationEvent", DateTime.UtcNow));
        Assert.True(await store.IsProcessedAsync(id));
    }
}
