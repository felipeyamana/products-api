using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ProductsApi.Data;
using ProductsApi.Data.Entities;
using ProductsApi.Messaging;
using Xunit;

namespace ProductsApi.IntegrationTests;

[Collection(MsSqlCollection.Name)]
public sealed class OutboxProcessorTests(MsSqlContainerFixture fixture) : IAsyncLifetime
{
    private static readonly DateTime Now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
    private readonly FixedTimeProvider time = new(Now);
    private readonly MessagingOptions settings = new()
    {
        BatchSize = 10,
        MaxAttempts = 3,
        LeaseSeconds = 120,
        RetryBaseDelaySeconds = 10,
        RetryMaxDelaySeconds = 600,
        RetentionDays = 7
    };

    public Task InitializeAsync() => fixture.ResetDatabaseAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task PublishPending_SendsDueMessagesInOrderAndMarksThemProcessed()
    {
        if (!fixture.IsEnabled)
        {
            return;
        }

        await SeedAsync(
            Message("due-1"),
            Message("due-2"),
            Message("not-due", nextAttemptAtUtc: Now.AddMinutes(1)),
            Message("done", processedAtUtc: Now.AddMinutes(-1)),
            Message("exhausted", attemptCount: settings.MaxAttempts));
        var transport = new RecordingTransport();
        await using var db = fixture.CreateDbContext();

        var claimed = await CreateProcessor(db, transport).PublishPendingAsync(default);

        Assert.Equal(2, claimed);
        Assert.Equal(["due-1", "due-2"], transport.Sent.Select(m => m.DeduplicationKey));
        var stored = await LoadAsync();
        Assert.All(
            stored.Where(m => m.DeduplicationKey.StartsWith("due-")),
            m =>
            {
                Assert.Equal(Now, m.ProcessedAtUtc);
                Assert.Equal(1, m.AttemptCount);
                Assert.Null(m.LastError);
            });
        Assert.Null(stored.Single(m => m.DeduplicationKey == "not-due").ProcessedAtUtc);
        Assert.Null(stored.Single(m => m.DeduplicationKey == "exhausted").ProcessedAtUtc);
    }

    [Fact]
    public async Task PublishPending_RecordsFailureAndBacksOff()
    {
        if (!fixture.IsEnabled)
        {
            return;
        }

        await SeedAsync(Message("failing"));
        var transport = new RecordingTransport { Failure = new InvalidOperationException("broker down") };
        await using var db = fixture.CreateDbContext();
        var processor = CreateProcessor(db, transport);

        await processor.PublishPendingAsync(default);

        var failed = (await LoadAsync()).Single();
        Assert.Null(failed.ProcessedAtUtc);
        Assert.Equal(1, failed.AttemptCount);
        Assert.Equal(Now.AddSeconds(10), failed.NextAttemptAtUtc);
        Assert.Equal("InvalidOperationException: broker down", failed.LastError);

        // Not retried before the backoff elapses, retried after it.
        Assert.Equal(0, await processor.PublishPendingAsync(default));
        time.Advance(TimeSpan.FromSeconds(10));
        transport.Failure = null;
        Assert.Equal(1, await processor.PublishPendingAsync(default));
        var recovered = (await LoadAsync()).Single();
        Assert.NotNull(recovered.ProcessedAtUtc);
        Assert.Equal(2, recovered.AttemptCount);
        Assert.Null(recovered.LastError);
    }

    [Fact]
    public async Task PublishPending_ClaimedMessagesAreInvisibleToOtherInstancesUntilLeaseExpires()
    {
        if (!fixture.IsEnabled)
        {
            return;
        }

        await SeedAsync(Message("leased"));
        await using var otherDb = fixture.CreateDbContext();
        var otherInstance = CreateProcessor(otherDb, new RecordingTransport());
        int? claimedByOtherInstance = null;
        var transport = new RecordingTransport
        {
            // Simulates a second instance polling while this one is mid-send.
            OnSend = async () => claimedByOtherInstance = await otherInstance.PublishPendingAsync(default)
        };
        await using var db = fixture.CreateDbContext();

        await CreateProcessor(db, transport).PublishPendingAsync(default);

        Assert.Equal(0, claimedByOtherInstance);
        Assert.Single(transport.Sent);
    }

    [Fact]
    public async Task PublishPending_ReclaimsMessageWhenInstanceDiedMidSend()
    {
        if (!fixture.IsEnabled)
        {
            return;
        }

        await SeedAsync(Message("orphaned"));
        await using var db = fixture.CreateDbContext();
        using var cancellation = new CancellationTokenSource();
        // Host shuts down after the claim but before the send completes.
        var crashed = CreateProcessor(db, new RecordingTransport
        {
            OnSend = async () =>
            {
                await cancellation.CancelAsync();
                cancellation.Token.ThrowIfCancellationRequested();
            }
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => crashed.PublishPendingAsync(cancellation.Token));

        var transport = new RecordingTransport();
        var survivor = CreateProcessor(db, transport);
        Assert.Equal(0, await survivor.PublishPendingAsync(default));
        time.Advance(TimeSpan.FromSeconds(settings.LeaseSeconds));
        Assert.Equal(1, await survivor.PublishPendingAsync(default));
        Assert.Single(transport.Sent);
    }

    [Fact]
    public async Task DeleteProcessed_RemovesOnlyProcessedMessagesPastRetention()
    {
        if (!fixture.IsEnabled)
        {
            return;
        }

        await SeedAsync(
            Message("old", processedAtUtc: Now.AddDays(-8)),
            Message("recent", processedAtUtc: Now.AddDays(-1)),
            Message("pending", createdAtUtc: Now.AddDays(-30)));
        await using var db = fixture.CreateDbContext();

        Assert.Equal(1, await CreateProcessor(db, new RecordingTransport()).DeleteProcessedAsync(default));

        Assert.Equal(["pending", "recent"], (await LoadAsync()).Select(m => m.DeduplicationKey).Order());
    }

    private OutboxProcessor CreateProcessor(AppDbContext db, IOutboxTransport transport) =>
        new(db, transport, Options.Create(settings), time, NullLogger<OutboxProcessor>.Instance);

    private static OutboxMessage Message(
        string key,
        DateTime? nextAttemptAtUtc = null,
        DateTime? processedAtUtc = null,
        DateTime? createdAtUtc = null,
        int attemptCount = 0) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            Type = "test.message.v1",
            DeduplicationKey = key,
            Payload = "{}",
            CreatedAtUtc = createdAtUtc ?? Now.AddMinutes(-5),
            NextAttemptAtUtc = nextAttemptAtUtc ?? Now,
            ProcessedAtUtc = processedAtUtc,
            AttemptCount = attemptCount
        };

    private async Task SeedAsync(params OutboxMessage[] messages)
    {
        await using var db = fixture.CreateDbContext();
        db.OutboxMessages.AddRange(messages);
        await db.SaveChangesAsync();
    }

    private async Task<List<OutboxMessage>> LoadAsync()
    {
        await using var db = fixture.CreateDbContext();
        return await db.OutboxMessages.AsNoTracking().OrderBy(m => m.Id).ToListAsync();
    }

    private sealed class RecordingTransport : IOutboxTransport
    {
        public List<OutboxMessage> Sent { get; } = [];
        public Exception? Failure { get; set; }
        public Func<Task>? OnSend { get; init; }

        public async Task SendAsync(OutboxMessage message, CancellationToken cancellationToken)
        {
            if (OnSend is not null)
            {
                await OnSend();
            }

            if (Failure is not null)
            {
                throw Failure;
            }

            Sent.Add(message);
        }
    }

    private sealed class FixedTimeProvider(DateTime utcNow) : TimeProvider
    {
        private DateTimeOffset now = new(utcNow);

        public override DateTimeOffset GetUtcNow() => now;

        public void Advance(TimeSpan by) => now += by;
    }
}
