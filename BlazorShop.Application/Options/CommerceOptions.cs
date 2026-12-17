namespace BlazorShop.Application.Options
{
    public sealed class CommerceOptions
    {
        public const string SectionName = "Commerce";

        public string Currency { get; set; } = string.Empty;

        /// <summary>Largest quantity of one product or variant in a checkout, after merging duplicate lines.</summary>
        public int MaxQuantityPerLine { get; set; } = 20;

        /// <summary>Largest number of distinct products or variants in a checkout.</summary>
        public int MaxLinesPerCheckout { get; set; } = 50;

        /// <summary>
        /// Largest number of recent card checkouts one customer may leave awaiting payment before
        /// a new one is refused. Each holds reserved stock until it is paid or expires.
        /// </summary>
        public int MaxOpenStripeCheckoutsPerUser { get; set; } = 3;
    }
}
