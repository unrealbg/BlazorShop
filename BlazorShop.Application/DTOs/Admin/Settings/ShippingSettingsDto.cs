namespace BlazorShop.Application.DTOs.Admin.Settings
{
    public class ShippingSettingsDto
    {
        public decimal StandardShippingFee { get; set; }

        /// <summary>Null when the store offers no free-shipping threshold.</summary>
        public decimal? FreeShippingThreshold { get; set; }

        /// <summary>The commerce currency both amounts are charged in; configured outside the admin API.</summary>
        public string Currency { get; set; } = string.Empty;
    }
}
