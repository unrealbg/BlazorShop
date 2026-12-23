namespace BlazorShop.Tests.Infrastructure
{
    using System.Security.Cryptography;

    using BlazorShop.Application;
    using BlazorShop.Application.Options;
    using BlazorShop.Infrastructure;
    using BlazorShop.Infrastructure.Services;

    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Options;

    using Xunit;

    public sealed class CheckoutLimitsConfigurationTests
    {
        [Theory]
        [InlineData(null, 35)]
        [InlineData("31", 31)]
        [InlineData("1440", 1440)]
        public void StripeSessionLifetime_DefaultsTo35_AndAcceptsStripesRange(string? configured, int expected)
        {
            using var provider = CreateInfrastructureProvider(configured);

            Assert.Equal(expected, provider.GetRequiredService<IOptions<StripeOptions>>().Value.CheckoutSessionLifetimeMinutes);
        }

        [Theory]
        [InlineData("0")]
        [InlineData("30")]
        [InlineData("1441")]
        public void StripeSessionLifetime_OutsideStripesRange_FailsValidation(string configured)
        {
            using var provider = CreateInfrastructureProvider(configured);

            var exception = Assert.Throws<OptionsValidationException>(
                () => provider.GetRequiredService<IOptions<StripeOptions>>().Value);
            Assert.Contains("Stripe:CheckoutSessionLifetimeMinutes must be between 31 and 1440.", exception.Failures);
        }

        [Fact]
        public void CommerceCaps_DefaultTo20_50_And3()
        {
            using var provider = CreateApplicationProvider();

            var options = provider.GetRequiredService<IOptions<CommerceOptions>>().Value;
            Assert.Equal(20, options.MaxQuantityPerLine);
            Assert.Equal(50, options.MaxLinesPerCheckout);
            Assert.Equal(3, options.MaxOpenStripeCheckoutsPerUser);
        }

        [Theory]
        [InlineData("MaxQuantityPerLine", "0")]
        [InlineData("MaxLinesPerCheckout", "-1")]
        [InlineData("MaxOpenStripeCheckoutsPerUser", "0")]
        public void CommerceCaps_MustBePositive(string key, string value)
        {
            using var provider = CreateApplicationProvider((key, value));

            Assert.Throws<OptionsValidationException>(
                () => provider.GetRequiredService<IOptions<CommerceOptions>>().Value);
        }

        [Fact]
        public void OpenStripeCheckoutLockKey_IsDeterministicAndScopedByDemoWorkspaceAndUser()
        {
            var production = InventoryReservationService.OpenStripeCheckoutLockKey(string.Empty, "user-1");

            Assert.Equal(production, InventoryReservationService.OpenStripeCheckoutLockKey(string.Empty, "user-1"));
            Assert.NotEqual(production, InventoryReservationService.OpenStripeCheckoutLockKey("demo-a", "user-1"));
            Assert.NotEqual(
                InventoryReservationService.OpenStripeCheckoutLockKey("demo-a", "user-1"),
                InventoryReservationService.OpenStripeCheckoutLockKey("demo-b", "user-1"));
            Assert.NotEqual(production, InventoryReservationService.OpenStripeCheckoutLockKey(string.Empty, "user-2"));
        }

        private static ServiceProvider CreateInfrastructureProvider(string? lifetimeMinutes)
        {
            var settings = new Dictionary<string, string?>
            {
                ["JWT:Key"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)),
                ["JWT:Issuer"] = "limits-issuer",
                ["JWT:Audience"] = "limits-audience",
            };
            if (lifetimeMinutes is not null)
            {
                settings["Stripe:CheckoutSessionLifetimeMinutes"] = lifetimeMinutes;
            }

            var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IConfiguration>(configuration);
            services.AddInfrastructure(configuration);
            return services.BuildServiceProvider();
        }

        private static ServiceProvider CreateApplicationProvider(params (string Key, string Value)[] commerce)
        {
            var settings = new Dictionary<string, string?>
            {
                ["Commerce:Currency"] = "EUR",
                ["ClientApp:BaseUrl"] = "https://shop.example.com",
            };
            foreach (var (key, value) in commerce)
            {
                settings[$"Commerce:{key}"] = value;
            }

            var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
            return new ServiceCollection().AddApplication(configuration).BuildServiceProvider();
        }
    }
}
