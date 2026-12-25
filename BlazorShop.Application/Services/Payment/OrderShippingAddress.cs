namespace BlazorShop.Application.Services.Payment
{
    using BlazorShop.Domain.Contracts.Payment;
    using BlazorShop.Domain.Entities.Payment;

    /// <summary>Writes and reads the purchase-time shipping address snapshot of an order.</summary>
    public static class OrderShippingAddress
    {
        public static void Apply(Order order, ShippingAddressDto? address)
        {
            ArgumentNullException.ThrowIfNull(order);

            var normalized = address?.Normalize();
            order.ShippingRecipientName = normalized?.RecipientName;
            order.ShippingPhone = normalized?.Phone;
            order.ShippingAddressLine1 = normalized?.AddressLine1;
            order.ShippingAddressLine2 = normalized?.AddressLine2;
            order.ShippingCity = normalized?.City;
            order.ShippingPostalCode = normalized?.PostalCode;
            order.ShippingCountry = normalized?.Country;
            order.ShippingNotes = normalized?.Notes;
        }

        /// <summary>Null when the order was placed before checkout collected an address.</summary>
        public static ShippingAddressDto? Read(Order order)
        {
            ArgumentNullException.ThrowIfNull(order);

            var address = new ShippingAddressDto
            {
                RecipientName = order.ShippingRecipientName,
                Phone = order.ShippingPhone,
                AddressLine1 = order.ShippingAddressLine1,
                AddressLine2 = order.ShippingAddressLine2,
                City = order.ShippingCity,
                PostalCode = order.ShippingPostalCode,
                Country = order.ShippingCountry,
                Notes = order.ShippingNotes,
            }.Normalize();
            return address == new ShippingAddressDto() ? null : address;
        }
    }
}
