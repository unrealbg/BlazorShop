namespace BlazorShop.Tests.Application.Validations
{
    using BlazorShop.Application.DTOs.Payment;
    using BlazorShop.Application.DTOs.UserIdentity;
    using BlazorShop.Application.Validations.Authentication;
    using BlazorShop.Application.Validations.Payment;
    using BlazorShop.Domain.Contracts.Authentication;
    using BlazorShop.Domain.Contracts.Payment;
    using BlazorShop.Testing;

    using Xunit;

    public sealed class ShippingAddressValidatorTests
    {
        public static TheoryData<string, int, bool> Fields => new()
        {
            { nameof(ShippingAddressDto.RecipientName), 120, true },
            { nameof(ShippingAddressDto.Phone), 40, true },
            { nameof(ShippingAddressDto.AddressLine1), 200, true },
            { nameof(ShippingAddressDto.AddressLine2), 200, false },
            { nameof(ShippingAddressDto.City), 100, true },
            { nameof(ShippingAddressDto.PostalCode), 32, true },
            { nameof(ShippingAddressDto.Country), 100, true },
            { nameof(ShippingAddressDto.Notes), 500, false },
        };

        [Theory]
        [MemberData(nameof(Fields))]
        public void Checkout_EnforcesPresenceAndTrimmedLengthOfEveryField(string field, int maxLength, bool required)
        {
            Assert.Equal(!required, IsValid(field, null));
            Assert.Equal(!required, IsValid(field, "   "));
            Assert.True(IsValid(field, new string('x', maxLength)));
            Assert.True(IsValid(field, $"  {new string('x', maxLength)}  "));
            Assert.False(IsValid(field, new string('x', maxLength + 1)));
            Assert.False(IsValid(field, "text\0text"));
            Assert.Equal(field == nameof(ShippingAddressDto.Notes), IsValid(field, "first\r\nsecond"));
        }

        [Fact]
        public void Checkout_RequiresAnAddress_AndNamesEveryMissingFieldOnce()
        {
            var missing = new CheckoutValidator().Validate(Checkout(null));
            var empty = new CheckoutValidator().Validate(Checkout(new ShippingAddressDto()));

            Assert.Equal("A shipping address is required.", Assert.Single(missing.Errors).ErrorMessage);
            Assert.Equal(
                ["Recipient name is required.", "Phone is required.", "Address line 1 is required.", "City is required.", "Postal code is required.", "Country is required."],
                empty.Errors.Select(error => error.ErrorMessage));
        }

        [Fact]
        public void UpdateProfile_AddressIsOptionalAndMayBePartial_ButLengthsAreEnforced()
        {
            static bool Valid(DefaultShippingAddress? address) =>
                new UpdateProfileValidator().Validate(new UpdateProfile { FullName = "Customer", DefaultShippingAddress = address }).IsValid;

            Assert.True(Valid(null));
            Assert.True(Valid(new DefaultShippingAddress { City = "Sofia" }));
            Assert.True(Valid(new DefaultShippingAddress { AddressLine1 = $" {new string('x', 200)} " }));
            Assert.False(Valid(new DefaultShippingAddress { AddressLine1 = new string('x', 201) }));
            Assert.False(Valid(new DefaultShippingAddress { AddressLine2 = new string('x', 201) }));
            Assert.False(Valid(new DefaultShippingAddress { City = new string('x', 101) }));
            Assert.False(Valid(new DefaultShippingAddress { PostalCode = new string('x', 33) }));
            Assert.False(Valid(new DefaultShippingAddress { Country = new string('x', 101) }));
            Assert.False(Valid(new DefaultShippingAddress { City = "So\0fia" }));
        }

        private static bool IsValid(string field, string? value)
        {
            var address = TestShippingAddress.Create();
            typeof(ShippingAddressDto).GetProperty(field)!.SetValue(address, value);
            return new CheckoutValidator().Validate(Checkout(address)).IsValid;
        }

        private static Checkout Checkout(ShippingAddressDto? address) => new()
        {
            PaymentMethodId = Guid.NewGuid(),
            Carts = [],
            ShippingAddress = address,
        };
    }
}
