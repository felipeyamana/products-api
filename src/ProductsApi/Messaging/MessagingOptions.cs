using System.ComponentModel.DataAnnotations;

namespace ProductsApi.Messaging;

public sealed class MessagingOptions
{
    public const string SectionName = "Messaging";

    /// <summary>
    /// When false, outbox messages are still recorded but nothing is published.
    /// They are sent once the dispatcher is enabled.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>e.g. "my-namespace.servicebus.windows.net". Uses DefaultAzureCredential (managed identity).</summary>
    public string? FullyQualifiedNamespace { get; set; }

    /// <summary>Local development / emulator only. Takes precedence over FullyQualifiedNamespace.</summary>
    public string? ConnectionString { get; set; }

    [Required]
    public string QueueName { get; set; } = "order-notifications";

    [Range(1, 300)]
    public int PollingIntervalSeconds { get; set; } = 5;

    [Range(1, 100)]
    public int BatchSize { get; set; } = 20;

    /// <summary>Attempts before a message is left for manual replay (see docs/order-notifications-outbox.md).</summary>
    [Range(1, 100)]
    public int MaxAttempts { get; set; } = 15;

    /// <summary>How long a claimed message stays invisible to other instances while it is being sent.</summary>
    [Range(30, 900)]
    public int LeaseSeconds { get; set; } = 120;

    [Range(1, 3600)]
    public int RetryBaseDelaySeconds { get; set; } = 10;

    [Range(1, 86400)]
    public int RetryMaxDelaySeconds { get; set; } = 600;

    [Range(1, 365)]
    public int RetentionDays { get; set; } = 7;
}
