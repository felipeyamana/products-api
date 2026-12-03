using Azure.Messaging.ServiceBus;
using Moq;
using ProductsApi.Data.Entities;
using ProductsApi.Messaging;
using ProductsApi.Messaging.Contracts;
using Xunit;

namespace ProductsApi.UnitTests;

public sealed class OutboxTests
{
    [Theory]
    [InlineData(1, 10)]
    [InlineData(2, 20)]
    [InlineData(3, 40)]
    [InlineData(7, 600)]
    [InlineData(100, 600)]
    public void RetryDelay_GrowsExponentiallyUpToTheCap(int attemptCount, int expectedSeconds)
    {
        var options = new MessagingOptions { RetryBaseDelaySeconds = 10, RetryMaxDelaySeconds = 600 };

        Assert.Equal(
            TimeSpan.FromSeconds(expectedSeconds),
            OutboxProcessor.RetryDelay(attemptCount, options));
    }

    [Fact]
    public void CheckoutSucceeded_SnapshotsOrderUsingPublicId()
    {
        var order = new Order
        {
            Id = 42,
            PublicId = Guid.NewGuid(),
            CustomerEmail = "customer@example.test",
            RecipientName = "Test Customer",
            CurrencyCode = "USD",
            Subtotal = 50,
            GrandTotal = 55,
            ShippingTotal = 5,
            PaidAtUtc = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc),
            ShippingAddressLine1 = "1 Test St",
            ShippingCity = "Testville",
            ShippingRegion = "TS",
            ShippingPostalCode = "00000",
            ShippingCountryCode = "US",
            Items =
            [
                new OrderItem { Id = 2, ProductName = "Second", Quantity = 1, UnitPrice = 20, LineTotal = 20 },
                new OrderItem { Id = 1, ProductName = "First", Quantity = 3, UnitPrice = 10, LineTotal = 30 }
            ]
        };

        var message = OrderMessages.CheckoutSucceeded(order);

        Assert.Equal(order.PublicId, message.OrderId);
        Assert.Equal(55, message.GrandTotal);
        Assert.Equal(order.PaidAtUtc, message.PaidAtUtc);
        Assert.Equal("Testville", message.ShippingAddress.City);
        Assert.Equal(["First", "Second"], message.Items.Select(item => item.ProductName));
    }

    [Fact]
    public void CheckoutSucceeded_RequiresPaidOrder() =>
        Assert.Throws<InvalidOperationException>(
            () => OrderMessages.CheckoutSucceeded(new Order()));

    [Fact]
    public async Task ServiceBusTransport_UsesStableMessageIdAndPropagatesTrace()
    {
        ServiceBusMessage? sent = null;
        var sender = new Mock<ServiceBusSender>();
        sender
            .Setup(x => x.SendMessageAsync(It.IsAny<ServiceBusMessage>(), It.IsAny<CancellationToken>()))
            .Callback<ServiceBusMessage, CancellationToken>((message, _) => sent = message)
            .Returns(Task.CompletedTask);
        var outboxMessage = new OutboxMessage
        {
            MessageId = Guid.NewGuid(),
            Type = OrderCheckoutSucceeded.MessageType,
            Payload = """{"orderId":"x"}""",
            TraceParent = "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01"
        };

        await new ServiceBusOutboxTransport(sender.Object).SendAsync(outboxMessage, default);

        Assert.NotNull(sent);
        Assert.Equal(outboxMessage.MessageId.ToString("D"), sent.MessageId);
        Assert.Equal(OrderCheckoutSucceeded.MessageType, sent.Subject);
        Assert.Equal("application/json", sent.ContentType);
        Assert.Equal(outboxMessage.Payload, sent.Body.ToString());
        Assert.Equal(OrderCheckoutSucceeded.MessageType, sent.ApplicationProperties["MessageType"]);
        Assert.Equal(outboxMessage.TraceParent, sent.ApplicationProperties["Diagnostic-Id"]);
    }
}
