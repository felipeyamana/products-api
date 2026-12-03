using ProductsApi.Data.Entities;

namespace ProductsApi.Messaging;

/// <summary>Sends one outbox message to the broker. Throws when the send did not succeed.</summary>
public interface IOutboxTransport
{
    Task SendAsync(OutboxMessage message, CancellationToken cancellationToken);
}
