namespace BlazorShop.Application.Services.Contracts.Admin
{
    using BlazorShop.Application.DTOs;
    using BlazorShop.Application.DTOs.Admin.Orders;
    using BlazorShop.Application.DTOs.Payment;
    using BlazorShop.Domain.Contracts;

    public interface IAdminOrderService
    {
        Task<PagedResult<GetOrder>> GetAsync(AdminOrderQueryDto query);

        Task<ServiceResponse<GetOrder>> GetByIdAsync(Guid id);

        Task<ServiceResponse<GetOrder>> UpdateTrackingAsync(Guid id, UpdateTrackingRequest request);

        Task<ServiceResponse<GetOrder>> UpdateShippingStatusAsync(Guid id, UpdateShippingStatusRequest request);

        Task<ServiceResponse<GetOrder>> UpdateAdminNoteAsync(Guid id, UpdateOrderAdminNoteRequest request);

        /// <summary>
        /// Cancels an unpaid, unfulfilled card or bank-transfer order and releases its reserved stock.
        /// Card orders are cancelled only after Stripe confirms the session expired unpaid.
        /// </summary>
        Task<ServiceResponse<GetOrder>> CancelOrderAsync(Guid id, CancellationToken cancellationToken = default);
    }
}
