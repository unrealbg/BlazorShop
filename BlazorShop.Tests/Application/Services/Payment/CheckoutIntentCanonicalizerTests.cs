namespace BlazorShop.Tests.Application.Services.Payment
{
    using BlazorShop.Application.DTOs.Payment;
    using BlazorShop.Application.Services.Payment;
    using BlazorShop.Domain.Contracts.Payment;

    using Xunit;

    public sealed class CheckoutIntentCanonicalizerTests
    {
        [Fact]
        public void ReorderedAndDuplicateLines_ProduceSameFingerprintAndGroupedIntent()
        {
            var productA = Guid.NewGuid();
            var productB = Guid.NewGuid();
            var paymentMethod = Guid.NewGuid();
            var split = CheckoutIntentCanonicalizer.Canonicalize(new Checkout
            {
                PaymentMethodId = paymentMethod,
                Carts =
                [
                    new CartLineRequest(productB, null, 2),
                    new CartLineRequest(productA, null, 1),
                    new CartLineRequest(productA, null, 2),
                ],
            });
            var grouped = CheckoutIntentCanonicalizer.Canonicalize(new Checkout
            {
                PaymentMethodId = paymentMethod,
                Carts =
                [
                    new CartLineRequest(productA, null, 3),
                    new CartLineRequest(productB, null, 2),
                ],
            });

            Assert.True(split.IsValid);
            Assert.Equal(split.Fingerprint, grouped.Fingerprint);
            Assert.Equal(2, split.Lines.Count);
            Assert.Equal(3, split.Lines.Single(line => line.ProductId == productA).Quantity);
        }

        [Fact]
        public void MaterialIntentChanges_ProduceDifferentFingerprints()
        {
            var product = Guid.NewGuid();
            var variant = Guid.NewGuid();
            var payment = Guid.NewGuid();
            var baseline = Fingerprint(payment, product, null, 1);

            Assert.NotEqual(baseline, Fingerprint(payment, product, null, 2));
            Assert.NotEqual(baseline, Fingerprint(payment, Guid.NewGuid(), null, 1));
            Assert.NotEqual(baseline, Fingerprint(payment, product, variant, 1));
            Assert.NotEqual(baseline, Fingerprint(Guid.NewGuid(), product, null, 1));
        }

        [Fact]
        public void EveryAddressField_ChangesTheFingerprint_ButSurroundingWhitespaceDoesNot()
        {
            var address = BlazorShop.Testing.TestShippingAddress.Create();
            var checkout = new Checkout
            {
                PaymentMethodId = Guid.NewGuid(),
                Carts = [new CartLineRequest(Guid.NewGuid(), null, 1)],
                ShippingAddress = address,
            };
            string Of(ShippingAddressDto? value)
            {
                checkout.ShippingAddress = value;
                return CheckoutIntentCanonicalizer.Canonicalize(checkout).Fingerprint!;
            }

            ShippingAddressDto[] changed =
            [
                address with { RecipientName = "Other" },
                address with { Phone = "Other" },
                address with { AddressLine1 = "Other" },
                address with { AddressLine2 = "Other" },
                address with { City = "Other" },
                address with { PostalCode = "Other" },
                address with { Country = "Other" },
                address with { Notes = "Other" },
            ];
            Assert.Equal(typeof(ShippingAddressDto).GetProperties().Length, changed.Length);
            Assert.Equal(changed.Length + 1, changed.Append(address).Select(Of).Distinct().Count());
            Assert.Equal(Of(address), Of(address with { City = $"  {address.City} ", Notes = $"{address.Notes}\n" }));
            Assert.Equal(Of(address with { AddressLine2 = null }), Of(address with { AddressLine2 = "  " }));
        }

        [Fact]
        public void AddressTextWithSeparators_CannotImitateAnotherAddress()
        {
            static string Of(ShippingAddressDto address) => CheckoutIntentCanonicalizer.Canonicalize(new Checkout
            {
                PaymentMethodId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
                Carts = [new CartLineRequest(Guid.Parse("11111111-1111-1111-1111-111111111111"), null, 1)],
                ShippingAddress = address,
            }).Fingerprint!;

            Assert.NotEqual(
                Of(new ShippingAddressDto { Country = "A\nshipping-notes:1:B" }),
                Of(new ShippingAddressDto { Country = "A", Notes = "B" }));
        }

        [Fact]
        public void BrowserAndServer_DeriveTheSameIntentIncludingTheAddress()
        {
            var payment = Guid.NewGuid();
            CartLineRequest[] lines = [new(Guid.NewGuid(), null, 2), new(Guid.NewGuid(), Guid.NewGuid(), 1)];
            var address = BlazorShop.Testing.TestShippingAddress.Create();

            var server = CheckoutIntentCanonicalizer.Canonicalize(new Checkout { PaymentMethodId = payment, Carts = lines, ShippingAddress = address });
            var browser = BlazorShop.Web.Shared.Services.CheckoutAttemptStore.CreateIntentSignature(
                new BlazorShop.Web.Shared.Models.Payment.Checkout { PaymentMethodId = payment, Carts = lines, ShippingAddress = address });

            Assert.Equal(server.Fingerprint, browser);
        }

        [Fact]
        public void InvalidOrOverflowingQuantities_AreRejectedBeforeHashing()
        {
            var product = Guid.NewGuid();
            var invalid = CheckoutIntentCanonicalizer.Canonicalize(new Checkout
            {
                PaymentMethodId = Guid.NewGuid(),
                Carts = [new CartLineRequest(product, null, 0)],
            });
            var overflow = CheckoutIntentCanonicalizer.Canonicalize(new Checkout
            {
                PaymentMethodId = Guid.NewGuid(),
                Carts =
                [
                    new CartLineRequest(product, null, int.MaxValue),
                    new CartLineRequest(product, null, 1),
                ],
            });

            Assert.False(invalid.IsValid);
            Assert.False(overflow.IsValid);
            Assert.Null(invalid.Fingerprint);
            Assert.Null(overflow.Fingerprint);
        }

        private static string Fingerprint(Guid payment, Guid product, Guid? variant, int quantity) =>
            CheckoutIntentCanonicalizer.Canonicalize(new Checkout
            {
                PaymentMethodId = payment,
                Carts = [new CartLineRequest(product, variant, quantity)],
            }).Fingerprint!;
    }
}
