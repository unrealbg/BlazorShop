namespace BlazorShop.Domain.Contracts.Payment
{
    /// <param name="FreeShippingThreshold">Subtotal from which shipping is free; null when the store offers no such threshold.</param>
    public sealed record ShippingPolicy(decimal StandardShippingFee, decimal? FreeShippingThreshold, string Currency)
    {
        public decimal CalculateFee(decimal subtotal) =>
            ShippingFeeCalculator.Calculate(subtotal, StandardShippingFee, FreeShippingThreshold);
    }
}
