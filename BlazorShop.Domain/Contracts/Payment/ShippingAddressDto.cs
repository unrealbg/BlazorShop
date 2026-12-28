namespace BlazorShop.Domain.Contracts.Payment
{
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// Delivery address of one checkout. Shared by the API and the browser client, like
    /// <see cref="CartLineRequest"/>, so both derive the same checkout intent from it.
    /// </summary>
    public sealed record ShippingAddressDto
    {
        public string? RecipientName { get; init; }

        public string? Phone { get; init; }

        public string? AddressLine1 { get; init; }

        public string? AddressLine2 { get; init; }

        public string? City { get; init; }

        public string? PostalCode { get; init; }

        public string? Country { get; init; }

        /// <summary>Optional delivery instructions for the courier.</summary>
        public string? Notes { get; init; }

        /// <summary>Trims every field and turns blank ones into null: the form that is stored and compared.</summary>
        public ShippingAddressDto Normalize() => new()
        {
            RecipientName = Clean(RecipientName),
            Phone = Clean(Phone),
            AddressLine1 = Clean(AddressLine1),
            AddressLine2 = Clean(AddressLine2),
            City = Clean(City),
            PostalCode = Clean(PostalCode),
            Country = Clean(Country),
            Notes = Clean(Notes),
        };

        /// <summary>
        /// Appends the normalized address to a checkout intent. Each value carries its length, so text
        /// containing separators can never make two different addresses look the same.
        /// </summary>
        public static void AppendIntent(StringBuilder canonical, ShippingAddressDto? address)
        {
            ArgumentNullException.ThrowIfNull(canonical);

            var normalized = (address ?? new ShippingAddressDto()).Normalize();
            Append("name", normalized.RecipientName);
            Append("phone", normalized.Phone);
            Append("line1", normalized.AddressLine1);
            Append("line2", normalized.AddressLine2);
            Append("city", normalized.City);
            Append("postal", normalized.PostalCode);
            Append("country", normalized.Country);
            Append("notes", normalized.Notes);

            void Append(string field, string? value) => canonical
                .Append("shipping-")
                .Append(field)
                .Append(':')
                .Append((value?.Length ?? 0).ToString(CultureInfo.InvariantCulture))
                .Append(':')
                .Append(value)
                .Append('\n');
        }

        private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
