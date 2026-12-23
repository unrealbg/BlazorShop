namespace BlazorShop.Web.Services
{
    /// <summary>Maps order, payment and fulfillment status names to the v2-status-* badge styles.</summary>
    public static class StatusTone
    {
        public static string For(string? status) => status switch
        {
            "Paid" or "Completed" or "Delivered" => "v2-status v2-status-success",
            "Confirmed" or "Shipped" or "InTransit" or "OutForDelivery" => "v2-status v2-status-info",
            "Pending" or "ReviewRequired" => "v2-status v2-status-warning",
            "Failed" or "Cancelled" => "v2-status v2-status-danger",
            _ => "v2-status",
        };
    }
}
