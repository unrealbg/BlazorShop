namespace BlazorShop.Tests.Infrastructure.Services
{
    using BlazorShop.Infrastructure.Services;
    using BlazorShop.Tests.TestUtilities;

    using Moq;

    using Stripe;
    using Stripe.Checkout;

    using Xunit;

    public sealed class StripeCheckoutSessionServiceTests
    {
        private readonly Mock<SessionService> _stripe = new(MockBehavior.Strict);

        [Fact]
        public async Task Demo_EveryOperationFailsClosedBeforeReachingStripe()
        {
            var gateway = new StripeCheckoutSessionService(FakeDemoRequestContext.Demo, _stripe.Object);

            await Assert.ThrowsAsync<InvalidOperationException>(async () => await gateway.CreateAsync(new SessionCreateOptions(), "key"));
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await gateway.GetAsync("cs_demo"));
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await gateway.ExpireAsync("cs_demo"));

            _stripe.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task Store_EveryOperationIsForwardedOnce()
        {
            var options = new SessionCreateOptions();
            var created = new Session();
            var read = new Session();
            var expired = new Session();
            _stripe.Setup(service => service.CreateAsync(options, It.Is<RequestOptions>(request => request.IdempotencyKey == "key"), It.IsAny<CancellationToken>()))
                .ReturnsAsync(created);
            _stripe.Setup(service => service.GetAsync("cs_store", null, null, It.IsAny<CancellationToken>())).ReturnsAsync(read);
            _stripe.Setup(service => service.ExpireAsync("cs_store", null, null, It.IsAny<CancellationToken>())).ReturnsAsync(expired);
            var gateway = new StripeCheckoutSessionService(FakeDemoRequestContext.Store, _stripe.Object);

            Assert.Same(created, await gateway.CreateAsync(options, "key"));
            Assert.Same(read, await gateway.GetAsync("cs_store"));
            Assert.Same(expired, await gateway.ExpireAsync("cs_store"));

            _stripe.VerifyAll();
        }
    }
}
