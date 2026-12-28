namespace BlazorShop.Web.Shared.Models.Payment
{
    using System.ComponentModel.DataAnnotations;

    using BlazorShop.Domain.Constants;
    using BlazorShop.Domain.Contracts.Payment;
    using BlazorShop.Web.Shared.Models.Authentication;

    /// <summary>The editable checkout address. The API repeats these checks and is authoritative.</summary>
    public class ShippingAddressModel
    {
        private const string TooLong = "{0} must be {1} characters or fewer.";
        private const string Missing = "{0} is required.";

        [Display(Name = "Recipient name")]
        [Required(ErrorMessage = Missing)]
        [StringLength(OrderConstraints.ShippingRecipientNameMaxLength, ErrorMessage = TooLong)]
        public string? RecipientName { get; set; }

        [Display(Name = "Phone")]
        [Required(ErrorMessage = Missing)]
        [StringLength(OrderConstraints.ShippingPhoneMaxLength, ErrorMessage = TooLong)]
        public string? Phone { get; set; }

        [Display(Name = "Address line 1")]
        [Required(ErrorMessage = Missing)]
        [StringLength(OrderConstraints.ShippingAddressLineMaxLength, ErrorMessage = TooLong)]
        public string? AddressLine1 { get; set; }

        [Display(Name = "Address line 2")]
        [StringLength(OrderConstraints.ShippingAddressLineMaxLength, ErrorMessage = TooLong)]
        public string? AddressLine2 { get; set; }

        [Display(Name = "City")]
        [Required(ErrorMessage = Missing)]
        [StringLength(OrderConstraints.ShippingCityMaxLength, ErrorMessage = TooLong)]
        public string? City { get; set; }

        [Display(Name = "Postal code")]
        [Required(ErrorMessage = Missing)]
        [StringLength(OrderConstraints.ShippingPostalCodeMaxLength, ErrorMessage = TooLong)]
        public string? PostalCode { get; set; }

        [Display(Name = "Country")]
        [Required(ErrorMessage = Missing)]
        [StringLength(OrderConstraints.ShippingCountryMaxLength, ErrorMessage = TooLong)]
        public string? Country { get; set; }

        [Display(Name = "Delivery notes")]
        [StringLength(OrderConstraints.ShippingNotesMaxLength, ErrorMessage = TooLong)]
        public string? Notes { get; set; }

        /// <summary>
        /// Fills what the customer has not typed yet. The saved address is applied only as a whole, so
        /// it never mixes with a different address that is already being entered.
        /// </summary>
        public void PrefillFrom(UserProfileModel profile)
        {
            ArgumentNullException.ThrowIfNull(profile);

            RecipientName = string.IsNullOrWhiteSpace(RecipientName) ? profile.FullName : RecipientName;
            Phone = string.IsNullOrWhiteSpace(Phone) ? profile.PhoneNumber : Phone;

            var hasAddress = new[] { AddressLine1, AddressLine2, City, PostalCode, Country }.Any(value => !string.IsNullOrWhiteSpace(value));
            if (hasAddress || profile.DefaultShippingAddress is not { } saved)
            {
                return;
            }

            AddressLine1 = saved.AddressLine1;
            AddressLine2 = saved.AddressLine2;
            City = saved.City;
            PostalCode = saved.PostalCode;
            Country = saved.Country;
        }

        public ShippingAddressDto ToDto() => new ShippingAddressDto
        {
            RecipientName = RecipientName,
            Phone = Phone,
            AddressLine1 = AddressLine1,
            AddressLine2 = AddressLine2,
            City = City,
            PostalCode = PostalCode,
            Country = Country,
            Notes = Notes,
        }.Normalize();
    }
}
