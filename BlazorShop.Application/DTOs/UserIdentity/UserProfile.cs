namespace BlazorShop.Application.DTOs.UserIdentity
{
    using BlazorShop.Domain.Contracts.Authentication;

    /// <summary>The signed-in user's own profile, used by the profile form and to prefill checkout.</summary>
    public class UserProfile
    {
        public string FullName { get; set; } = string.Empty;

        public string? Email { get; set; }

        public string? PhoneNumber { get; set; }

        public DefaultShippingAddress DefaultShippingAddress { get; set; } = new();
    }
}
