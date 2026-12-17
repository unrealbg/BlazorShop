namespace BlazorShop.Application.Options
{
    public sealed class StripeOptions
    {
        public const string SectionName = "Stripe";

        // Stripe rejects a Checkout Session expiring less than 30 minutes or more than 24 hours
        // after creation; the lower bound keeps one minute of clock-skew margin.
        public const int MinCheckoutSessionLifetimeMinutes = 31;

        public const int MaxCheckoutSessionLifetimeMinutes = 1440;

        public bool Enabled { get; set; }

        public string SecretKey { get; set; } = string.Empty;

        public string WebhookSecret { get; set; } = string.Empty;

        /// <summary>
        /// Lifetime of a new Stripe Checkout Session. It is fixed in the persisted initialization
        /// snapshot, so every retry of one checkout sends the same expiry.
        /// </summary>
        public int CheckoutSessionLifetimeMinutes { get; set; } = 35;

        public bool HasValidCheckoutSessionLifetime() =>
            CheckoutSessionLifetimeMinutes is >= MinCheckoutSessionLifetimeMinutes and <= MaxCheckoutSessionLifetimeMinutes;
    }
}
