namespace BlazorShop.Application.DTOs.UserIdentity
{
    using System.ComponentModel.DataAnnotations;

    using BlazorShop.Domain.Contracts.Authentication;

    public class UpdateProfile
    {
        [Required]
        public string FullName { get; set; } = string.Empty;

        /// <summary>
        /// Optional and only accepted when it equals the current address: the sign-in email is
        /// changed through the verified change-email flow, never here.
        /// </summary>
        [EmailAddress]
        public string? Email { get; set; }

        [Phone]
        public string? PhoneNumber { get; set; }

        /// <summary>
        /// Null keeps the saved address, so a client that does not know this field cannot erase it.
        /// Blank fields clear the saved values.
        /// </summary>
        public DefaultShippingAddress? DefaultShippingAddress { get; set; }
    }
}
