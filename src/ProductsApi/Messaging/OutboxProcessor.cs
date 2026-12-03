using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ProductsApi.Data;
using ProductsApi.Data.Entities;

namespace ProductsApi.Messaging;

/// <summary>
/// One dispatch cycle: claims due messages, sends them, records the outcome.
/// Safe to run on several instances at once; delivery is at-least-once.
/// </summary>
public sealed class OutboxProcessor(
    AppDbContext dbContext,
    IOutboxTransport transport,
    IOptions<MessagingOptions> options,
    TimeProvider timeProvider,
    ILogger<OutboxProcessor> logger)
{
    private const int MaxErrorLength = 2000;

    /// <returns>The number of messages claimed in this batch.</returns>
    public async Task<int> PublishPendingAsync(CancellationToken cancellationToken)
    {
        var messages = await ClaimBatchAsync(cancellationToken);

        foreach (var message in messages)
        {
            try
            {
                await transport.SendAsync(message, cancellationToken);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                await MarkFailedAsync(message, exception);
                continue;
            }

            // Not cancellable: the message is already on the queue, so record it
            // to avoid an unnecessary duplicate after shutdown.
            await MarkProcessedAsync(message.Id);
        }

        return messages.Count;
    }

    public Task<int> DeleteProcessedAsync(CancellationToken cancellationToken)
    {
        var cutoff = timeProvider.GetUtcNow().UtcDateTime
            .AddDays(-options.Value.RetentionDays);

        return dbContext.OutboxMessages
            .Where(message => message.ProcessedAtUtc != null && message.ProcessedAtUtc < cutoff)
            .ExecuteDeleteAsync(cancellationToken);
    }

    internal static TimeSpan RetryDelay(int attemptCount, MessagingOptions options)
    {
        var exponent = Math.Clamp(attemptCount - 1, 0, 30);
        var seconds = options.RetryBaseDelaySeconds * Math.Pow(2, exponent);
        return TimeSpan.FromSeconds(Math.Min(seconds, options.RetryMaxDelaySeconds));
    }

    private Task<List<OutboxMessage>> ClaimBatchAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var leaseUntil = utcNow.AddSeconds(settings.LeaseSeconds);

        // Pushing NextAttemptAtUtc forward is the lease: other instances skip these rows
        // (READPAST) and, if this instance dies mid-send, the rows become due again.
        // AttemptCount is incremented on claim so crashes also count as attempts.
        return dbContext.OutboxMessages
            .FromSqlInterpolated($"""
                WITH [batch] AS
                (
                    SELECT TOP ({settings.BatchSize}) *
                    FROM [OutboxMessages] WITH (ROWLOCK, UPDLOCK, READPAST)
                    WHERE [ProcessedAtUtc] IS NULL
                      AND [NextAttemptAtUtc] <= {utcNow}
                      AND [AttemptCount] < {settings.MaxAttempts}
                    ORDER BY [Id]
                )
                UPDATE [batch]
                SET [NextAttemptAtUtc] = {leaseUntil},
                    [AttemptCount] = [AttemptCount] + 1
                OUTPUT [inserted].*
                """)
            .AsNoTracking()
            .ToListAsync(cancellationToken);
    }

    private Task MarkProcessedAsync(long id)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        return dbContext.OutboxMessages
            .Where(message => message.Id == id)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(message => message.ProcessedAtUtc, utcNow)
                .SetProperty(message => message.LastError, (string?)null));
    }

    private async Task MarkFailedAsync(OutboxMessage message, Exception exception)
    {
        var settings = options.Value;
        var nextAttemptAtUtc = timeProvider.GetUtcNow().UtcDateTime
            .Add(RetryDelay(message.AttemptCount, settings));
        var error = $"{exception.GetType().Name}: {exception.Message}";
        if (error.Length > MaxErrorLength)
        {
            error = error[..MaxErrorLength];
        }

        await dbContext.OutboxMessages
            .Where(stored => stored.Id == message.Id)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(stored => stored.NextAttemptAtUtc, nextAttemptAtUtc)
                .SetProperty(stored => stored.LastError, error));

        if (message.AttemptCount >= settings.MaxAttempts)
        {
            logger.LogError(
                exception,
                "Outbox message {MessageId} of type {MessageType} failed {AttemptCount} times and will not be retried automatically.",
                message.MessageId,
                message.Type,
                message.AttemptCount);
        }
        else
        {
            logger.LogWarning(
                exception,
                "Outbox message {MessageId} of type {MessageType} failed on attempt {AttemptCount}; retrying at {NextAttemptAtUtc}.",
                message.MessageId,
                message.Type,
                message.AttemptCount,
                nextAttemptAtUtc);
        }
    }
}
