using Azure.Messaging.ServiceBus;
using ProductsApi.Data.Entities;

namespace ProductsApi.Messaging;

public sealed class ServiceBusOutboxTransport(ServiceBusSender sender) : IOutboxTransport
{
    // Property the Azure SDK uses to propagate trace context to consumers.
    private const string DiagnosticIdProperty = "Diagnostic-Id";

    public Task SendAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        var serviceBusMessage = new ServiceBusMessage(BinaryData.FromString(message.Payload))
        {
            // Stable across retries: the consumer dedupes on it (Basic tier has no
            // broker-side duplicate detection).
            MessageId = message.MessageId.ToString("D"),
            Subject = message.Type,
            ContentType = "application/json"
        };
        serviceBusMessage.ApplicationProperties["MessageType"] = message.Type;
        if (message.TraceParent is not null)
        {
            serviceBusMessage.ApplicationProperties[DiagnosticIdProperty] = message.TraceParent;
        }

        return sender.SendMessageAsync(serviceBusMessage, cancellationToken);
    }
}
