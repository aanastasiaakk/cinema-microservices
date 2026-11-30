using System.Collections.Concurrent;

namespace Auth.Api.Services;

public sealed record EmailMessage(string To, string Subject, string Body, string? Link, DateTime SentAt);

/// <summary>Відправлення листів (підтвердження email, скидання пароля).</summary>
public interface IEmailSender
{
    Task SendAsync(string to, string subject, string body, string? link, CancellationToken ct);
}

/// <summary>
/// Mock для Development: лист не відправляється, а логується і кладеться в «скриньку» (останні 100 листів),
/// яку видно на GET /auth/dev/emails — так у демо можна взяти токен підтвердження. У Production — справжній SMTP/SendGrid.
/// </summary>
public sealed class DevEmailSender(ILogger<DevEmailSender> logger) : IEmailSender
{
    private static readonly ConcurrentQueue<EmailMessage> Outbox = new();

    public static IReadOnlyList<EmailMessage> Sent => Outbox.Reverse().ToList();

    public Task SendAsync(string to, string subject, string body, string? link, CancellationToken ct)
    {
        Outbox.Enqueue(new EmailMessage(to, subject, body, link, DateTime.UtcNow));
        while (Outbox.Count > 100) Outbox.TryDequeue(out _);
        logger.LogInformation("[DEV EMAIL] to {To}: {Subject}. Link: {Link}", to, subject, link);
        return Task.CompletedTask;
    }
}
