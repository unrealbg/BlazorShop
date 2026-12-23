namespace BlazorShop.Application.Options
{
    /// <summary>
    /// Background reconciliation of abandoned Stripe checkouts. The sweeper never releases stock
    /// on its own: it asks Stripe for the session state and applies only a confirmed outcome.
    /// It is a no-op whenever <see cref="StripeOptions.Enabled"/> is false.
    /// </summary>
    public sealed class StripeCheckoutSweeperOptions
    {
        public const string SectionName = "StripeCheckoutSweeper";

        public const int MaxPollSeconds = 3600;

        public const int MaxBatchSize = 200;

        public const int MaxGraceMinutes = 1440;

        public bool Enabled { get; set; } = true;

        public int PollSeconds { get; set; } = 60;

        /// <summary>Maximum number of eligible checkouts reconciled with Stripe per tick.</summary>
        public int BatchSize { get; set; } = 20;

        /// <summary>Extra time after the Stripe session expiry before the sweeper looks at it.</summary>
        public int GraceMinutes { get; set; } = 10;

        public bool HasValidPollSeconds() => PollSeconds is > 0 and <= MaxPollSeconds;

        public bool HasValidBatchSize() => BatchSize is > 0 and <= MaxBatchSize;

        public bool HasValidGraceMinutes() => GraceMinutes is >= 0 and <= MaxGraceMinutes;
    }
}
