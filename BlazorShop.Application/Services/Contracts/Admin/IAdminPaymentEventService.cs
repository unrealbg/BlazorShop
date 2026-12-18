namespace BlazorShop.Application.Services.Contracts.Admin
{
    using BlazorShop.Application.DTOs;
    using BlazorShop.Application.DTOs.Admin.PaymentEvents;
    using BlazorShop.Domain.Contracts;

    /// <summary>
    /// Operator view of Stripe events that require attention. Resolution is manual: the operator
    /// settles the payment in Stripe and records a note here; nothing is refunded or restocked.
    /// </summary>
    public interface IAdminPaymentEventService
    {
        Task<ServiceResponse<PagedResult<AdminPaymentEventDto>>> GetAsync(
            AdminPaymentEventQueryDto query,
            CancellationToken cancellationToken = default);

        Task<ServiceResponse<AdminPaymentEventCountDto>> CountAsync(
            string? status,
            CancellationToken cancellationToken = default);

        Task<ServiceResponse<AdminPaymentEventDto>> ResolveAsync(
            Guid id,
            ResolvePaymentEventRequest request,
            string? resolvedByUserId,
            CancellationToken cancellationToken = default);
    }
}
