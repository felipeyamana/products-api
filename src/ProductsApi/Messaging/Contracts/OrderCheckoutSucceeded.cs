namespace ProductsApi.Messaging.Contracts;

/// <summary>
/// Published once per order when its payment is confirmed. It carries a snapshot of the
/// order at payment time, so the consumer can send the confirmation email without calling back.
/// Breaking changes must ship as a new type (v2) next to this one, never by editing it.
/// </summary>
public sealed record OrderCheckoutSucceeded(
    Guid OrderId,
    string CustomerEmail,
    string RecipientName,
    string CurrencyCode,
    decimal Subtotal,
    decimal DiscountTotal,
    decimal ShippingTotal,
    decimal TaxTotal,
    decimal GrandTotal,
    DateTime PaidAtUtc,
    OrderCheckoutSucceededAddress ShippingAddress,
    IReadOnlyList<OrderCheckoutSucceededItem> Items)
{
    public const string MessageType = "order.checkout-succeeded.v1";

    public static string DeduplicationKey(Guid orderId) =>
        $"order-checkout-succeeded:{orderId:D}";
}

public sealed record OrderCheckoutSucceededAddress(
    string Line1,
    string? Line2,
    string City,
    string Region,
    string PostalCode,
    string CountryCode);

public sealed record OrderCheckoutSucceededItem(
    string ProductName,
    string? ProductExternalId,
    int Quantity,
    decimal UnitPrice,
    decimal DiscountAmount,
    decimal LineTotal);
