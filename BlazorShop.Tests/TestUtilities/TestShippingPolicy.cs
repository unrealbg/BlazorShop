namespace BlazorShop.Testing;

using BlazorShop.Application.Services.Contracts.Payment;
using BlazorShop.Domain.Contracts.Payment;

/// <summary>A fixed shipping policy for tests that build the checkout by hand.</summary>
internal sealed class TestShippingPolicy(decimal fee, decimal? freeFrom) : IShippingPolicyProvider
{
    /// <summary>For tests about something else, whose totals are product prices only.</summary>
    public static TestShippingPolicy NoFee { get; } = new(0m, null);

    public Task<ShippingPolicy> GetAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new ShippingPolicy(fee, freeFrom, "EUR"));
}
