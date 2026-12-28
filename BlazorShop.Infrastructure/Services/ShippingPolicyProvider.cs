namespace BlazorShop.Infrastructure.Services
{
    using BlazorShop.Application.Options;
    using BlazorShop.Application.Services.Contracts.Payment;
    using BlazorShop.Domain.Contracts.Payment;
    using BlazorShop.Domain.Entities;
    using BlazorShop.Infrastructure.Data;

    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.Options;

    public sealed class ShippingPolicyProvider : IShippingPolicyProvider
    {
        private readonly AppDbContext _db;
        private readonly CommerceOptions _commerceOptions;

        public ShippingPolicyProvider(AppDbContext db, IOptions<CommerceOptions> commerceOptions)
        {
            _db = db;
            _commerceOptions = commerceOptions.Value;
        }

        public async Task<ShippingPolicy> GetAsync(CancellationToken cancellationToken = default)
        {
            // Reading must not create the settings row; the entity defaults are the policy until then.
            var settings = await _db.AdminSettings
                .AsNoTracking()
                .OrderBy(settings => settings.Id)
                .FirstOrDefaultAsync(cancellationToken) ?? new AdminSettings();
            return new ShippingPolicy(
                settings.StandardShippingFee,
                settings.FreeShippingThreshold,
                _commerceOptions.Currency);
        }
    }
}
