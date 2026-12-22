namespace BlazorShop.Infrastructure.Services
{
    using BlazorShop.Application.Services.Contracts.Demo;

    using Stripe.Checkout;

    public sealed class StripeCheckoutSessionService : IStripeCheckoutSessionService
    {
        private readonly SessionService _sessionService;
        private readonly IDemoRequestContext _demoRequestContext;

        public StripeCheckoutSessionService(IDemoRequestContext demoRequestContext)
            : this(demoRequestContext, new SessionService())
        {
        }

        public StripeCheckoutSessionService(IDemoRequestContext demoRequestContext, SessionService sessionService)
        {
            _demoRequestContext = demoRequestContext;
            _sessionService = sessionService;
        }

        public Task<Session> CreateAsync(
            SessionCreateOptions options,
            string idempotencyKey,
            CancellationToken cancellationToken = default)
        {
            EnsureNotDemo();
            return _sessionService.CreateAsync(
                options,
                new Stripe.RequestOptions { IdempotencyKey = idempotencyKey },
                cancellationToken);
        }

        public Task<Session> GetAsync(
            string sessionId,
            CancellationToken cancellationToken = default)
        {
            EnsureNotDemo();
            return _sessionService.GetAsync(sessionId, cancellationToken: cancellationToken);
        }

        public Task<Session> ExpireAsync(
            string sessionId,
            CancellationToken cancellationToken = default)
        {
            EnsureNotDemo();
            return _sessionService.ExpireAsync(sessionId, cancellationToken: cancellationToken);
        }

        // Last line of defense: callers already answer demo requests without reaching Stripe.
        private void EnsureNotDemo()
        {
            if (_demoRequestContext.IsDemo)
            {
                throw new InvalidOperationException("Stripe is unavailable in an isolated demo workspace.");
            }
        }
    }
}
