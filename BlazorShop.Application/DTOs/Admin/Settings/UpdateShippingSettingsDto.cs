namespace BlazorShop.Application.DTOs.Admin.Settings
{
    public class UpdateShippingSettingsDto
    {
        /// <summary>Nullable so a request that omits the fee is rejected instead of making shipping free.</summary>
        public decimal? StandardShippingFee { get; set; }

        public decimal? FreeShippingThreshold { get; set; }
    }
}
