namespace BlazorShop.Domain.Entities.Identity
{
    using Microsoft.AspNetCore.Identity;

    public class AppUser : IdentityUser
    {
        public string FullName { get; set; } = string.Empty;

        public DateTime CreatedOn { get; set; } = DateTime.UtcNow;

        public bool RequirePasswordChange { get; set; }

        // Optional default delivery address; it only prefills checkout.
        public string? ShippingAddressLine1 { get; set; }

        public string? ShippingAddressLine2 { get; set; }

        public string? ShippingCity { get; set; }

        public string? ShippingPostalCode { get; set; }

        public string? ShippingCountry { get; set; }
    }
}
