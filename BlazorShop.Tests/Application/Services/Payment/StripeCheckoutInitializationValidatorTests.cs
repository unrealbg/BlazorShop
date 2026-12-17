namespace BlazorShop.Tests.Application.Services.Payment
{
    using BlazorShop.Application.DTOs.Payment;
    using BlazorShop.Application.Services.Payment;

    using Xunit;

    public sealed class StripeCheckoutInitializationValidatorTests
    {
        private static readonly DateTime Expiry = new(2030, 1, 2, 3, 4, 5, DateTimeKind.Utc);

        [Fact]
        public void Version2_WithoutExpiry_RemainsValid()
        {
            Assert.True(StripeCheckoutInitializationValidator.TryValidateAuthoritativeTotal(Snapshot(2, null), out var error));
            Assert.Null(error);
        }

        [Fact]
        public void Version3_WithUtcExpiry_IsValid()
        {
            Assert.True(StripeCheckoutInitializationValidator.TryValidateAuthoritativeTotal(Snapshot(3, Expiry), out var error));
            Assert.Null(error);
        }

        [Theory]
        [InlineData(3, null)]
        [InlineData(3, DateTimeKind.Local)]
        [InlineData(3, DateTimeKind.Unspecified)]
        [InlineData(2, DateTimeKind.Utc)]
        public void ExpiryInconsistentWithTheSnapshotVersion_IsRejected(int version, DateTimeKind? kind)
        {
            var expiry = kind is null ? (DateTime?)null : DateTime.SpecifyKind(Expiry, kind.Value);

            Assert.False(StripeCheckoutInitializationValidator.TryValidateAuthoritativeTotal(Snapshot(version, expiry), out var error));
            Assert.Equal("The card payment session expiry snapshot is missing or invalid.", error);
        }

        [Fact]
        public void Version3_StillValidatesTheAuthoritativeTotal()
        {
            var snapshot = Snapshot(3, Expiry) with { ExpectedAmountMinor = 1 };

            Assert.False(StripeCheckoutInitializationValidator.TryValidateAuthoritativeTotal(snapshot, out var error));
            Assert.Equal("The card payment line total does not match the immutable order total.", error);
        }

        private static StripeCheckoutInitialization Snapshot(int version, DateTime? expiresAtUtc) => new(
            version,
            Guid.NewGuid(),
            "STRIPE-TEST-1",
            Guid.NewGuid(),
            2500,
            "EUR",
            ["card"],
            "payment",
            [new StripeCheckoutLineItem(Guid.NewGuid(), null, "Camera", null, 1, 2500, "eur")],
            "https://shop.example.com/payment-success",
            "https://shop.example.com/payment-cancel",
            expiresAtUtc);
    }
}
