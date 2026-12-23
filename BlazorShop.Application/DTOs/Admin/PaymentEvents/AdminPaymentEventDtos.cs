namespace BlazorShop.Application.DTOs.Admin.PaymentEvents
{
    /// <summary>A Stripe event recorded as requiring operator attention.</summary>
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
    }

    public class AdminPaymentEventQueryDto
    {
        /// <summary>unresolved (default), resolved or all.</summary>
        public string? Status { get; set; }

        public int Page { get; set; } = 1;

        public int PageSize { get; set; } = 20;
    }

    public class AdminPaymentEventCountDto
    {
        public string Status { get; set; } = string.Empty;

        public int Count { get; set; }
    }

    public class ResolvePaymentEventRequest
    {
        public string? ResolutionNote { get; set; }
    }
}
