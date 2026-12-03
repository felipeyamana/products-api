namespace ProductsApi.Data.Entities;

/// <summary>
/// A message recorded in the same transaction as the business change that produced it.
/// The outbox dispatcher publishes it to Azure Service Bus afterwards.
/// </summary>
public sealed class OutboxMessage
{
    public long Id { get; set; }

    /// <summary>Sent as the Service Bus MessageId; consumers dedupe on it.</summary>
    public Guid MessageId { get; set; }

    /// <summary>Versioned contract name, e.g. "order.checkout-succeeded.v1".</summary>
    public string Type { get; set; } = "";

    /// <summary>Unique business key that prevents the same event from being recorded twice.</summary>
    public string DeduplicationKey { get; set; } = "";

    public string Payload { get; set; } = "";

    /// <summary>W3C trace id of the operation that produced the message, if any.</summary>
    public string? TraceParent { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    /// <summary>When the message may next be claimed. Doubles as the claim lease.</summary>
    public DateTime NextAttemptAtUtc { get; set; }

    public int AttemptCount { get; set; }
    public string? LastError { get; set; }
    public DateTime? ProcessedAtUtc { get; set; }
}
