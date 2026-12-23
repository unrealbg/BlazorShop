namespace BlazorShop.Infrastructure.Services
{
    public interface IStripeWebhookService
    {
        Task<StripeWebhookHandlingResult> HandleAsync(
            string payload,
            string signature,
            CancellationToken cancellationToken = default);
    }

    public enum StripeWebhookHandlingResult
    {
        Processed,
        Duplicate,
        Rejected,
        RequiresAttention,
        Ignored,
        InvalidSignature,
        TransientFailure,
    }
}
