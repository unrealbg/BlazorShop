namespace BlazorShop.Application.Services.Contracts.Payment
{
    using BlazorShop.Domain.Contracts.Payment;

    public interface IShippingPolicyProvider
    {
        /// <summary>The policy stored now, in the store's commerce currency. Never cached: checkout charges with it.</summary>
        Task<ShippingPolicy> GetAsync(CancellationToken cancellationToken = default);
    }
}
