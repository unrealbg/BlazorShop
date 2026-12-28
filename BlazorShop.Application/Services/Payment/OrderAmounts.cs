namespace BlazorShop.Application.Services.Payment
{
    using BlazorShop.Domain.Entities.Payment;

    public static class OrderAmounts
    {
        /// <summary>
        /// The product subtotal to show. An order without a stored one gets the only value its other
        /// amounts allow, which is what the CK_Orders_TotalAmount_Components constraint states.
        /// </summary>
        public static decimal Subtotal(Order order) => order.SubtotalAmount > 0m
            ? order.SubtotalAmount
            : order.TotalAmount - order.ShippingAmount - order.TaxAmount + order.DiscountAmount;
    }
}
