namespace BlazorShop.Testing;

using BlazorShop.Domain.Contracts.Payment;

/// <summary>A complete, synthetic delivery address for tests that place an order.</summary>
internal static class TestShippingAddress
{
    public static ShippingAddressDto Create() => new()
    {
        RecipientName = "Synthetic Recipient",
        Phone = "+359 2 000 0000",
        AddressLine1 = "10 Test Street",
        AddressLine2 = "Floor 2",
        City = "Sofia",
        PostalCode = "1000",
        Country = "Bulgaria",
        Notes = "Ring twice",
    };
}
