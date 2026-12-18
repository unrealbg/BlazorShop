namespace BlazorShop.Web.Shared.Models.Authentication
{
    using System.ComponentModel.DataAnnotations;

    public class UpdateProfileModel
    {
        [Required]
        public string FullName { get; set; } = string.Empty;

        /// <summary>
        /// Not edited here: the API keeps the sign-in email unless it is changed through the
        /// verified change-email flow. Left null so the profile form never sends it.
        /// </summary>
        [EmailAddress]
        public string? Email { get; set; }

        [Phone]
        public string? PhoneNumber { get; set; }
    }
}
