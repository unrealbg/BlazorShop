namespace BlazorShop.API.RateLimiting
{
    using System.Globalization;
    using System.Text.Json;
    using System.Threading.RateLimiting;

    using Microsoft.AspNetCore.Http;

    /// <summary>
    /// The one 429 response of the API, shared by the IP-keyed middleware policies and the
    /// user-keyed filter so the two cannot drift.
    /// </summary>
    public static class RateLimitRejectionResponse
    {
        public const string Message = "Too many requests. Please try again later.";

        public static TimeSpan? GetRetryAfter(RateLimitLease lease) =>
            lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter) ? retryAfter : null;

        public static async Task WriteAsync(HttpContext context, TimeSpan? retryAfter, CancellationToken cancellationToken)
        {
            context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            if (retryAfter is { } delay)
            {
                context.Response.Headers.RetryAfter =
                    ((long)Math.Ceiling(Math.Max(delay.TotalSeconds, 0))).ToString(CultureInfo.InvariantCulture);
            }

            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(JsonSerializer.Serialize(new { message = Message }), cancellationToken);
        }
    }
}
