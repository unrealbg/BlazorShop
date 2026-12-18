namespace BlazorShop.Application.Services.Contracts.Payment
{
    using BlazorShop.Domain.Entities.Payment;

    /// <summary>
    /// Settles one pending Stripe order from Stripe's own session state, outside any checkout
    /// idempotency lease. Stock is released only when Stripe confirms the session expired unpaid.
    /// </summary>
    public interface IStripeOrderReconciler
    {
        Task<StripeOrderReconciliationResult> ReconcileAsync(
            Guid orderId,
            CancellationToken cancellationToken = default);
    }

    public enum StripeOrderReconciliationOutcome
    {
        /// <summary>Stripe confirmed payment; the order is now paid and its stock consumed.</summary>
        ReconciledPaid,

        /// <summary>Stripe confirmed the session expired unpaid; the order is cancelled and its stock released.</summary>
        ReconciledCancelled,

        /// <summary>The payment transaction was already Paid, Failed or Cancelled; nothing was changed.</summary>
        AlreadyTerminal,

        /// <summary>Stripe still reports a payable session; stock stays reserved.</summary>
        StillOpen,

        /// <summary>No Stripe session id was recorded, so Stripe cannot be asked; needs manual review.</summary>
        MissingProviderSession,

        /// <summary>The persisted checkout snapshot needed to verify Stripe's answer is gone; needs manual review.</summary>
        MissingInitializationSnapshot,

        /// <summary>Card payments are disabled; nothing was read from Stripe or written.</summary>
        StripeDisabled,

        /// <summary>The order has no Stripe payment transaction.</summary>
        NotFound,

        /// <summary>Stripe or the local state could not be confirmed; stock stays reserved.</summary>
        Unresolved,
    }

    public sealed record StripeOrderReconciliationResult(
        StripeOrderReconciliationOutcome Outcome,
        Guid OrderId,
        Guid? PaymentTransactionId = null,
        PaymentTransactionStatus? PaymentStatus = null,
        string? Reason = null);
}
