namespace BlazorShop.Tests.Application.Services.Payment
{
    using System.Globalization;

    using BlazorShop.Application.Services.Payment;
    using BlazorShop.Domain.Contracts.Payment;
    using BlazorShop.Domain.Entities.Payment;

    using Xunit;

    public sealed class ShippingFeeCalculatorTests
    {
        [Theory]
        [InlineData("50", "0", "100", "0")] // no standard fee
        [InlineData("50", "0", null, "0")]
        [InlineData("50", "-1", "100", "0")]
        [InlineData("99.99", "4.99", "100", "4.99")] // just below the threshold
        [InlineData("100.00", "4.99", "100", "0")] // exactly at it
        [InlineData("100.01", "4.99", "100", "0")]
        [InlineData("250", "4.99", "100", "0")]
        [InlineData("0", "4.99", "100", "4.99")]
        [InlineData("1000000", "4.99", null, "4.99")] // threshold disabled
        public void Calculate_ChargesTheStandardFeeOnlyBelowTheThreshold(string subtotal, string fee, string? threshold, string expected)
        {
            var policy = new ShippingPolicy(Number(fee), threshold is null ? null : Number(threshold), "EUR");

            Assert.Equal(Number(expected), ShippingFeeCalculator.Calculate(Number(subtotal), policy.StandardShippingFee, policy.FreeShippingThreshold));
            Assert.Equal(Number(expected), policy.CalculateFee(Number(subtotal)));
        }

        [Theory]
        [InlineData("20", "0", "0", "0", "20")] // stored total only
        [InlineData("24.99", "0", "4.99", "0", "20")]
        [InlineData("26.99", "0", "4.99", "2", "20")]
        [InlineData("24.99", "20", "4.99", "0", "20")]
        [InlineData("30", "28", "4.99", "0", "28")] // a stored subtotal always wins
        public void Subtotal_FallsBackToTheOtherAmounts_WhenTheOrderHasNone(string total, string subtotal, string shipping, string tax, string expected)
        {
            var order = new Order
            {
                TotalAmount = Number(total),
                SubtotalAmount = Number(subtotal),
                ShippingAmount = Number(shipping),
                TaxAmount = Number(tax),
            };

            Assert.Equal(Number(expected), OrderAmounts.Subtotal(order));
        }

        private static decimal Number(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);
    }
}
