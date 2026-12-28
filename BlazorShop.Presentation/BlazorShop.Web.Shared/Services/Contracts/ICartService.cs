namespace BlazorShop.Web.Shared.Services.Contracts
{
    using BlazorShop.Domain.Contracts.Payment;
    using BlazorShop.Web.Shared.Models;
    using BlazorShop.Web.Shared.Models.Payment;

    public interface ICartService
    {
        Task<ServiceResponse<CheckoutResult>> Checkout(Checkout checkout);

        Task<QueryResult<ShippingPolicy>> GetShippingPolicyAsync();
    }
}
