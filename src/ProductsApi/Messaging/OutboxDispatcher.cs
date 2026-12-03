using Microsoft.Extensions.Options;

namespace ProductsApi.Messaging;

/// <summary>Polls the outbox and publishes pending messages until the host stops.</summary>
public sealed class OutboxDispatcher(
    IServiceScopeFactory scopeFactory,
    IOptions<MessagingOptions> options,
    TimeProvider timeProvider,
    ILogger<OutboxDispatcher> logger) : BackgroundService
{
    private static readonly TimeSpan CleanupInterval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        using var timer = new PeriodicTimer(
            TimeSpan.FromSeconds(settings.PollingIntervalSeconds),
            timeProvider);
        var nextCleanupAtUtc = timeProvider.GetUtcNow();

        try
        {
            do
            {
                try
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    var processor = scope.ServiceProvider.GetRequiredService<OutboxProcessor>();

                    // Keep draining while full batches come back, so a backlog
                    // doesn't wait one polling interval per batch.
                    while (await processor.PublishPendingAsync(stoppingToken) == settings.BatchSize)
                    {
                    }

                    if (timeProvider.GetUtcNow() >= nextCleanupAtUtc)
                    {
                        await processor.DeleteProcessedAsync(stoppingToken);
                        nextCleanupAtUtc = timeProvider.GetUtcNow() + CleanupInterval;
                    }
                }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    // e.g. the database is unreachable; try again on the next tick.
                    logger.LogError(exception, "Outbox dispatch cycle failed.");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
