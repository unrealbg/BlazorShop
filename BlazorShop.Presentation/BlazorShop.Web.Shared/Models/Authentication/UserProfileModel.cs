namespace BlazorShop.Web.Shared.Models.Authentication
{
    using BlazorShop.Domain.Contracts.Authentication;

    public class UserProfileModel
    {
        public string FullName { get; set; } = string.Empty;

        public string? Email { get; set; }

        public string? PhoneNumber { get; set; }

        public DefaultShippingAddress? DefaultShippingAddress { get; set; }
    }
}
