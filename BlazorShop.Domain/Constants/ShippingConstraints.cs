namespace BlazorShop.Domain.Constants
{
    public static class ShippingConstraints
    {
        /// <summary>Policy of a store whose administrator has not saved any settings yet.</summary>
        public const decimal DefaultStandardShippingFee = 4.99m;

        public const decimal DefaultFreeShippingThreshold = 100.00m;

        public const decimal StandardShippingFeeMax = 1_000m;

        public const decimal FreeShippingThresholdMax = 1_000_000m;
    }
}
