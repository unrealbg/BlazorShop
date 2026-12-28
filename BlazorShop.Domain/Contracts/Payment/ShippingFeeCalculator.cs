namespace BlazorShop.Domain.Contracts.Payment
{
    /// <summary>
    /// The only shipping-fee rule. The server charges with it and checkout previews with it, so both
    /// reach the same amount from the same policy.
    /// </summary>
    public static class ShippingFeeCalculator
    {
        public static decimal Calculate(decimal subtotal, decimal standardFee, decimal? freeThreshold) =>
            standardFee <= 0m || (freeThreshold.HasValue && subtotal >= freeThreshold.Value)
                ? 0m
                : standardFee;
    }
}
