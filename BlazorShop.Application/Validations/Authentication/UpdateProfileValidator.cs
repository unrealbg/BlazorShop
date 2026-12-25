namespace BlazorShop.Application.Validations.Authentication
{
    using BlazorShop.Application.DTOs.UserIdentity;
    using BlazorShop.Domain.Constants;
    using BlazorShop.Domain.Contracts.Authentication;

    using FluentValidation;

    /// <summary>The default address is optional and may be partly filled; checkout asks for the rest.</summary>
    public class UpdateProfileValidator : AbstractValidator<UpdateProfile>
    {
        public UpdateProfileValidator()
        {
            RuleFor(profile => profile.DefaultShippingAddress).SetValidator(new DefaultShippingAddressValidator()!);
        }
    }

    public class DefaultShippingAddressValidator : AbstractValidator<DefaultShippingAddress>
    {
        public DefaultShippingAddressValidator()
        {
            RuleLevelCascadeMode = CascadeMode.Stop;
            RuleFor(address => address.AddressLine1).ShippingText("Address line 1", OrderConstraints.ShippingAddressLineMaxLength);
            RuleFor(address => address.AddressLine2).ShippingText("Address line 2", OrderConstraints.ShippingAddressLineMaxLength);
            RuleFor(address => address.City).ShippingText("City", OrderConstraints.ShippingCityMaxLength);
            RuleFor(address => address.PostalCode).ShippingText("Postal code", OrderConstraints.ShippingPostalCodeMaxLength);
            RuleFor(address => address.Country).ShippingText("Country", OrderConstraints.ShippingCountryMaxLength);
        }
    }
}
