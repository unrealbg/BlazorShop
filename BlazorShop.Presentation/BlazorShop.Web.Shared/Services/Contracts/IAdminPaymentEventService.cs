namespace BlazorShop.Web.Shared.Services.Contracts
{
    using BlazorShop.Web.Shared.Models;
    using BlazorShop.Web.Shared.Models.Admin.PaymentEvents;

    public interface IAdminPaymentEventService
    {
        Task<QueryResult<PagedResult<AdminPaymentEventDto>>> GetAsync(
            string status = AdminPaymentEventStatus.Unresolved,
            int page = 1,
            int pageSize = 20);

        Task<QueryResult<AdminPaymentEventCountDto>> GetCountAsync(string status = AdminPaymentEventStatus.Unresolved);

        Task<ServiceResponse<AdminPaymentEventDto>> ResolveAsync(Guid id, ResolvePaymentEventRequest request);
    }
}
