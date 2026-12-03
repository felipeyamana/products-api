using System.Diagnostics;
using System.Text.Json;
using ProductsApi.Data;
using ProductsApi.Data.Entities;

namespace ProductsApi.Messaging;

/// <summary>
/// Adds outbox messages to the current <see cref="AppDbContext"/>. Nothing is published here:
/// the message is committed by the caller's SaveChanges, in the caller's transaction.
/// </summary>
public sealed class OutboxWriter(AppDbContext dbContext, TimeProvider timeProvider)
{
    internal static readonly JsonSerializerOptions SerializerOptions =
        new(JsonSerializerDefaults.Web);

    public void Enqueue<TPayload>(
        string type,
        string deduplicationKey,
        TPayload payload)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        dbContext.OutboxMessages.Add(new OutboxMessage
        {
            MessageId = Guid.CreateVersion7(),
            Type = type,
            DeduplicationKey = deduplicationKey,
            Payload = JsonSerializer.Serialize(payload, SerializerOptions),
            TraceParent = Activity.Current?.Id,
            CreatedAtUtc = utcNow,
            NextAttemptAtUtc = utcNow
        });
    }
}
