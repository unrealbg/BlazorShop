namespace BlazorShop.Application.DTOs.Payment
{
    /// <summary>
    /// The persisted Stripe Session request. Version 3 adds <see cref="ExpiresAtUtc"/>, fixed once
    /// when the snapshot is first written; version 2 snapshots have none and keep Stripe's default.
    /// </summary>
    public sealed record StripeCheckoutInitialization(
        int Version,
        Guid OrderId,
        string OrderReference,
        Guid PaymentTransactionId,
        long ExpectedAmountMinor,
        string Currency,
        IReadOnlyList<string> PaymentMethodTypes,
        string Mode,
        IReadOnlyList<StripeCheckoutLineItem> Lines,
        string SuccessUrl,
        string CancelUrl,
        DateTime? ExpiresAtUtc = null);

    public sealed record StripeCheckoutLineItem(
        Guid ProductId,
        Guid? ProductVariantId,
        string ProductName,
        string? Description,
        int Quantity,
        long UnitAmount,
        string Currency);

    public sealed record CheckoutProviderInitialization(
        DateTime StartedOn,
        StripeCheckoutInitialization Initialization);
}
