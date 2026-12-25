namespace BlazorShop.Application.Validations.Payment
{
    using BlazorShop.Application.DTOs.Payment;
    using BlazorShop.Domain.Constants;
    using BlazorShop.Domain.Contracts.Payment;

    using FluentValidation;

    /// <summary>
    /// Every new checkout needs a delivery address, whatever the payment method. Cart lines and the
    /// payment method are checked by the checkout intent canonicalizer and the orchestrator.
    /// </summary>
    public class CheckoutValidator : AbstractValidator<Checkout>
    {
        public CheckoutValidator()
        {
            RuleFor(checkout => checkout.ShippingAddress)
                .NotNull()
                .WithMessage("A shipping address is required.")
                .SetValidator(new ShippingAddressValidator()!);
        }
    }

    public class ShippingAddressValidator : AbstractValidator<ShippingAddressDto>
    {
        public ShippingAddressValidator()
        {
            RuleLevelCascadeMode = CascadeMode.Stop;
            RuleFor(address => address.RecipientName).RequiredShippingText("Recipient name", OrderConstraints.ShippingRecipientNameMaxLength);
            RuleFor(address => address.Phone).RequiredShippingText("Phone", OrderConstraints.ShippingPhoneMaxLength);
            RuleFor(address => address.AddressLine1).RequiredShippingText("Address line 1", OrderConstraints.ShippingAddressLineMaxLength);
            RuleFor(address => address.AddressLine2).ShippingText("Address line 2", OrderConstraints.ShippingAddressLineMaxLength);
            RuleFor(address => address.City).RequiredShippingText("City", OrderConstraints.ShippingCityMaxLength);
            RuleFor(address => address.PostalCode).RequiredShippingText("Postal code", OrderConstraints.ShippingPostalCodeMaxLength);
            RuleFor(address => address.Country).RequiredShippingText("Country", OrderConstraints.ShippingCountryMaxLength);
            RuleFor(address => address.Notes).ShippingText("Delivery notes", OrderConstraints.ShippingNotesMaxLength, multiline: true);
        }
    }
}
