namespace BlazorShop.Tests.Application.Validations
{
    using System.Globalization;

    using BlazorShop.Application.DTOs.Admin.Settings;
    using BlazorShop.Application.Validations.Settings;

    using Xunit;

    public sealed class UpdateShippingSettingsDtoValidatorTests
    {
        [Theory]
        [InlineData("0", null, null)]
        [InlineData("4.99", "100", null)]
        [InlineData("1000", "1000000", null)]
        [InlineData("4.990", "0.01", null)]
        [InlineData(null, "100", "Standard shipping fee is required.")]
        [InlineData("-0.01", "100", "Standard shipping fee must be between 0 and 1,000.")]
        [InlineData("1000.01", "100", "Standard shipping fee must be between 0 and 1,000.")]
        [InlineData("4.995", "100", "Standard shipping fee can have at most two decimal places.")]
        [InlineData("4.99", "0", "Free shipping threshold must be greater than 0 and at most 1,000,000, or empty to disable it.")]
        [InlineData("4.99", "-5", "Free shipping threshold must be greater than 0 and at most 1,000,000, or empty to disable it.")]
        [InlineData("4.99", "1000000.01", "Free shipping threshold must be greater than 0 and at most 1,000,000, or empty to disable it.")]
        [InlineData("4.99", "99.999", "Free shipping threshold can have at most two decimal places.")]
        public void Validate_AcceptsOnlyChargeableAmounts(string? fee, string? threshold, string? expectedError)
        {
            var result = new UpdateShippingSettingsDtoValidator().Validate(new UpdateShippingSettingsDto
            {
                StandardShippingFee = Number(fee),
                FreeShippingThreshold = Number(threshold),
            });

            Assert.Equal(expectedError, result.Errors.SingleOrDefault()?.ErrorMessage);
        }

        private static decimal? Number(string? value) =>
            value is null ? null : decimal.Parse(value, CultureInfo.InvariantCulture);
    }
}
