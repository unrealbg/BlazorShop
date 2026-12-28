namespace BlazorShop.Domain.Contracts.Authentication
{
    /// <summary>The optional default delivery address of a customer profile. It only prefills checkout.</summary>
    public sealed record DefaultShippingAddress
    {
        public string? AddressLine1 { get; init; }

        public string? AddressLine2 { get; init; }

        public string? City { get; init; }

        public string? PostalCode { get; init; }

        public string? Country { get; init; }

        /// <summary>Trims every field and turns blank ones into null.</summary>
        public DefaultShippingAddress Normalize() => new()
        {
            AddressLine1 = Clean(AddressLine1),
            AddressLine2 = Clean(AddressLine2),
            City = Clean(City),
            PostalCode = Clean(PostalCode),
            Country = Clean(Country),
        };

        private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
