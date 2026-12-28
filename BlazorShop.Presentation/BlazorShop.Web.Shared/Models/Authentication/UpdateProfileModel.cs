namespace BlazorShop.Web.Shared.Models.Authentication
{
    using System.ComponentModel.DataAnnotations;
    using System.Text.Json.Serialization;

    using BlazorShop.Domain.Constants;
    using BlazorShop.Domain.Contracts.Authentication;

    public class UpdateProfileModel
    {
        private const string TooLong = "{0} must be {1} characters or fewer.";
        private string? _phoneNumber;

        [Required]
        public string FullName { get; set; } = string.Empty;

        /// <summary>
        /// Not edited here: the API keeps the sign-in email unless it is changed through the
        /// verified change-email flow. Left null so the profile form never sends it.
        /// </summary>
        [EmailAddress]
        public string? Email { get; set; }

        /// <summary>Optional: a cleared input is "no phone", which the phone check would otherwise reject.</summary>
        [Phone]
        public string? PhoneNumber
        {
            get => _phoneNumber;
            set => _phoneNumber = string.IsNullOrWhiteSpace(value) ? null : value;
        }

        // Flat inputs, because data-annotation validation does not descend into nested objects.
        [JsonIgnore]
        [Display(Name = "Address line 1")]
        [StringLength(OrderConstraints.ShippingAddressLineMaxLength, ErrorMessage = TooLong)]
        public string? ShippingAddressLine1 { get; set; }

        [JsonIgnore]
        [Display(Name = "Address line 2")]
        [StringLength(OrderConstraints.ShippingAddressLineMaxLength, ErrorMessage = TooLong)]
        public string? ShippingAddressLine2 { get; set; }

        [JsonIgnore]
        [Display(Name = "City")]
        [StringLength(OrderConstraints.ShippingCityMaxLength, ErrorMessage = TooLong)]
        public string? ShippingCity { get; set; }

        [JsonIgnore]
        [Display(Name = "Postal code")]
        [StringLength(OrderConstraints.ShippingPostalCodeMaxLength, ErrorMessage = TooLong)]
        public string? ShippingPostalCode { get; set; }

        [JsonIgnore]
        [Display(Name = "Country")]
        [StringLength(OrderConstraints.ShippingCountryMaxLength, ErrorMessage = TooLong)]
        public string? ShippingCountry { get; set; }

        /// <summary>The address as the API receives it; blank fields clear the saved values.</summary>
        public DefaultShippingAddress DefaultShippingAddress => new DefaultShippingAddress
        {
            AddressLine1 = ShippingAddressLine1,
            AddressLine2 = ShippingAddressLine2,
            City = ShippingCity,
            PostalCode = ShippingPostalCode,
            Country = ShippingCountry,
        }.Normalize();

        public static UpdateProfileModel From(UserProfileModel profile)
        {
            ArgumentNullException.ThrowIfNull(profile);
            return new UpdateProfileModel
            {
                FullName = profile.FullName,
                PhoneNumber = profile.PhoneNumber,
                ShippingAddressLine1 = profile.DefaultShippingAddress?.AddressLine1,
                ShippingAddressLine2 = profile.DefaultShippingAddress?.AddressLine2,
                ShippingCity = profile.DefaultShippingAddress?.City,
                ShippingPostalCode = profile.DefaultShippingAddress?.PostalCode,
                ShippingCountry = profile.DefaultShippingAddress?.Country,
            };
        }
    }
}
