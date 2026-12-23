namespace BlazorShop.Web.Shared.Models.Admin.PaymentEvents
{
    /// <summary>A Stripe event the API recorded as requiring operator attention.</summary>
    public class AdminPaymentEventDto
    {
        public Guid Id { get; set; }

        public string ProviderEventId { get; set; } = string.Empty;

        public string EventType { get; set; } = string.Empty;

        public string Outcome { get; set; } = string.Empty;

        public Guid? OrderId { get; set; }

        public string? OrderReference { get; set; }

        public Guid? PaymentTransactionId { get; set; }

        public long? ExpectedAmountMinor { get; set; }

        public string? Currency { get; set; }

        public string? FailureReason { get; set; }

        public DateTime ReceivedOn { get; set; }

        public DateTime? ProcessedOn { get; set; }

        public DateTime? ResolvedOn { get; set; }

        public string? ResolvedByUserId { get; set; }

        public string? ResolutionNote { get; set; }

        public bool IsResolved => ResolvedOn.HasValue;
    }

    public class AdminPaymentEventCountDto
    {
        public string Status { get; set; } = string.Empty;

        public int Count { get; set; }
    }

    public class ResolvePaymentEventRequest
    {
        public const int MaxResolutionNoteLength = 2000;

        public string? ResolutionNote { get; set; }
    }

    public static class AdminPaymentEventStatus
    {
        public const string Unresolved = "unresolved";
        public const string Resolved = "resolved";
        public const string All = "all";
    }
}
