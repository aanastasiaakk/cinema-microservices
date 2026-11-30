using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Reviews.Application.Caching;
using Reviews.Application.Common.Diagnostics;
using Reviews.Application.Common.Interfaces;
using Reviews.Application.Common.Messaging;
using Reviews.Domain.Interfaces;

namespace Reviews.Application.Movies.Commands.SyncMovieTitle;

/// <summary>
/// Лаб. 08: команда синхронізації денормалізованої назви фільму з Каталогу (подія MovieRenamed).
/// Політика дублювання Лаб. 01: movieTitle у відгуках і обговореннях — копія, джерело істини — Каталог.
/// </summary>
public sealed record SyncMovieTitleCommand(Guid EventId, long MovieId, string NewTitle, DateTime OccurredAt) : ICommand<SyncMovieTitleResult>;

public sealed record SyncMovieTitleResult(bool Duplicate, long ReviewsUpdated, long DiscussionsUpdated);

public sealed class SyncMovieTitleCommandValidator : AbstractValidator<SyncMovieTitleCommand>
{
    public SyncMovieTitleCommandValidator()
    {
        RuleFor(x => x.EventId).NotEmpty();
        RuleFor(x => x.MovieId).GreaterThan(0);
        RuleFor(x => x.NewTitle).NotEmpty().MaximumLength(200);
    }
}

/// <summary>
/// Ідемпотентна обробка: 1) EventId уже в processedEvents → пропуск; 2) updateMany у reviews і discussions
/// (з умовою movieTitleSyncedAt &lt; occurredAt — повтор нічого не змінює); 3) запис EventId (унікальний індекс).
/// Aspire запускає MongoDB як standalone-сервер, де багатодокументних транзакцій немає, тому кроки 2–3 не в одній
/// транзакції; натомість крок 2 сам ідемпотентний: якщо збій стався між 2 і 3, повторна доставка застосує ту саму
/// назву ще раз без змін і лише допише EventId.
/// </summary>
public sealed class SyncMovieTitleCommandHandler(IReviewRepository reviews, IDiscussionRepository discussions,
                                                 IProcessedEventStore processed, ICacheInvalidator cache,
                                                 ILogger<SyncMovieTitleCommandHandler> logger)
    : IRequestHandler<SyncMovieTitleCommand, SyncMovieTitleResult>
{
    private const string EventType = "MovieRenamedIntegrationEvent";

    public async Task<SyncMovieTitleResult> Handle(SyncMovieTitleCommand cmd, CancellationToken ct)
    {
        using var activity = ReviewsTelemetry.Source.StartActivity("SyncMovieTitle");
        activity?.SetTag("movie.id", cmd.MovieId);
        activity?.SetTag("messaging.message.id", cmd.EventId.ToString());

        if (await processed.IsProcessedAsync(cmd.EventId, ct))
        {
            logger.LogInformation("Duplicate {EventType} {EventId} for movie {MovieId} skipped (already in processedEvents)",
                EventType, cmd.EventId, cmd.MovieId);
            return new SyncMovieTitleResult(true, 0, 0);
        }

        var reviewCount = await reviews.RenameMovieAsync(cmd.MovieId, cmd.NewTitle, cmd.OccurredAt, ct);
        var discussionCount = await discussions.RenameMovieAsync(cmd.MovieId, cmd.NewTitle, cmd.OccurredAt, ct);
        cache.Invalidate(CacheKeys.MovieRating(cmd.MovieId));              // рейтинг фільму містить movieTitle

        var marked = await processed.TryMarkProcessedAsync(cmd.EventId, EventType, cmd.OccurredAt, ct);
        logger.LogInformation("Movie {MovieId} title synced to '{MovieTitle}': {Reviews} reviews, {Discussions} discussions updated. Event {EventId}{Note}",
            cmd.MovieId, cmd.NewTitle, reviewCount, discussionCount, cmd.EventId, marked ? "" : " (marked concurrently)");
        return new SyncMovieTitleResult(false, reviewCount, discussionCount);
    }
}
