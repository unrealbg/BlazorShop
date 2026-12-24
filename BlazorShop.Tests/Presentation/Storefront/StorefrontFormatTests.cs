namespace BlazorShop.Tests.Presentation.Storefront
{
    using System.Globalization;

    using BlazorShop.Storefront.Services;

    using Xunit;

    public sealed class StorefrontFormatTests
    {
        [Theory]
        [InlineData("86", "€ 86.00")]
        [InlineData("0", "€ 0.00")]
        [InlineData("1234.5", "€ 1234.50")]
        public void Price_UsesOneFormatInEveryCulture(string amount, string expected)
        {
            var culture = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("bg-BG");
                Assert.Equal(expected, StorefrontFormat.Price(decimal.Parse(amount, CultureInfo.InvariantCulture)));
            }
            finally
            {
                CultureInfo.CurrentCulture = culture;
            }
        }

        [Theory]
        [InlineData(null, "")]
        [InlineData("  ", "")]
        [InlineData("Short text.", "Short text.")]
        [InlineData("Made for bright days", "Made for…")]
        [InlineData("Made for, bright", "Made for…")]
        [InlineData("Exactly here", "Exactly here")]
        [InlineData("Unbreakableword", "Unbreakablew…")]
        public void Truncate_EndsOnAWholeWord(string? value, string expected)
        {
            Assert.Equal(expected, StorefrontFormat.Truncate(value, 12));
        }
    }
}
