using MediatR;
using Platform.EventBus;
using Reviews.Application.Movies.Commands.SyncMovieTitle;

namespace Reviews.WebApi.IntegrationEvents;

/// <summary>Контракт події Каталогу з боку споживача (власна копія: сервіси не ділять збірку з подіями).</summary>
public sealed record MovieRenamedIntegrationEvent(long MovieId, short ReleaseYear, string OldTitle, string NewTitle) : IntegrationEvent;

public static class CatalogSubscription
{
    /// <summary>Черга сервісу відгуків: лише movie.renamed (зміни сеансів відгукам не потрібні).</summary>
    public static readonly EventSubscription Reviews = new(
        Queue: "reviews.catalog-sync",
        Exchange: EventTopology.CatalogExchange,
        RoutingKeys: ["movie.renamed"]);
}

/// <summary>
/// Обробник інтеграційної події → команда MediatR (CQRS): бізнес-логіка лишається в Application,
/// а через pipeline проходять ті самі Logging/Validation/Performance behaviors, що й для HTTP-команд.
/// </summary>
public sealed class MovieRenamedHandler(ISender sender, ILogger<MovieRenamedHandler> logger)
    : IIntegrationEventHandler<MovieRenamedIntegrationEvent>
{
    public async Task HandleAsync(MovieRenamedIntegrationEvent e, CancellationToken ct)
    {
        var result = await sender.Send(new SyncMovieTitleCommand(e.EventId, e.MovieId, e.NewTitle, e.OccurredAt), ct);
        if (!result.Duplicate)
            logger.LogInformation("MovieRenamed {EventId}: movie {MovieId} '{OldTitle}' → '{NewTitle}', {Reviews} reviews and {Discussions} discussions updated, correlation {CorrelationId}",
                e.EventId, e.MovieId, e.OldTitle, e.NewTitle, result.ReviewsUpdated, result.DiscussionsUpdated, e.CorrelationId);
    }
}
