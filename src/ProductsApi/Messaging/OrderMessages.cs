using ProductsApi.Data.Entities;
using ProductsApi.Messaging.Contracts;

namespace ProductsApi.Messaging;

/// <summary>Maps order entities to published contracts, keeping contracts free of EF types.</summary>
public static class OrderMessages
{
    public static OrderCheckoutSucceeded CheckoutSucceeded(Order order) =>
        new(
            order.PublicId,
            order.CustomerEmail,
            order.RecipientName,
            order.CurrencyCode,
            order.Subtotal,
            order.DiscountTotal,
            order.ShippingTotal,
            order.TaxTotal,
            order.GrandTotal,
            order.PaidAtUtc ?? throw new InvalidOperationException(
                "A checkout-succeeded message requires a paid order."),
            new OrderCheckoutSucceededAddress(
                order.ShippingAddressLine1,
                order.ShippingAddressLine2,
                order.ShippingCity,
                order.ShippingRegion,
                order.ShippingPostalCode,
                order.ShippingCountryCode),
            order.Items
                .OrderBy(item => item.Id)
                .Select(item => new OrderCheckoutSucceededItem(
                    item.ProductName,
                    item.ProductExternalId,
                    item.Quantity,
                    item.UnitPrice,
                    item.DiscountAmount,
                    item.LineTotal))
                .ToList());
}
