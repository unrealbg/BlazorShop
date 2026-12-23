namespace BlazorShop.Domain.Entities.Payment
{
    public enum PaymentProviderEventOutcome
    {
        Pending,
        Processed,
        Rejected,
        Ignored,

        /// <summary>
        /// Stripe reports money that the local order cannot accept (or a failure for an order
        /// already treated as paid). Recorded for an operator; order and stock are left untouched.
        /// </summary>
        RequiresAttention,
    }
}
