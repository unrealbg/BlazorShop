namespace BlazorShop.API.Controllers
{
    using System.IO;

    using BlazorShop.Infrastructure.Services;

    using Microsoft.AspNetCore.Authorization;
    using Microsoft.AspNetCore.Mvc;
    using Microsoft.AspNetCore.RateLimiting;

    [ApiController]
    [Route("api/stripe/webhook")]
    [AllowAnonymous]
    [DisableRateLimiting]
    public sealed class StripeWebhookController : ControllerBase
    {
        /// <summary>Stripe event payloads are a few kilobytes; anything above 1 MiB is refused unread.</summary>
        public const int MaxPayloadBytes = 1_048_576;

        private const int ReadChunkBytes = 16 * 1024;

        private readonly IStripeWebhookService _webhookService;

        public StripeWebhookController(IStripeWebhookService webhookService)
        {
            _webhookService = webhookService;
        }

        [HttpPost]
        [Consumes("application/json")]
        [RequestSizeLimit(MaxPayloadBytes)]
        public async Task<IActionResult> Handle(CancellationToken cancellationToken)
        {
            // Bounded even where the server does not enforce RequestSizeLimit: at most
            // MaxPayloadBytes + 1 bytes are buffered before the request is refused.
            var payload = await ReadBoundedPayloadAsync(Request, cancellationToken);
            if (payload is null)
            {
                return StatusCode(StatusCodes.Status413PayloadTooLarge);
            }

            var signature = Request.Headers["Stripe-Signature"].ToString();
            var result = await _webhookService.HandleAsync(payload, signature, cancellationToken);

            return result switch
            {
                StripeWebhookHandlingResult.Processed => Ok(),
                StripeWebhookHandlingResult.Duplicate => Ok(),
                StripeWebhookHandlingResult.Rejected => Ok(),
                // Durably recorded for an operator: acknowledge so Stripe stops retrying.
                StripeWebhookHandlingResult.RequiresAttention => Ok(),
                StripeWebhookHandlingResult.Ignored => Ok(),
                StripeWebhookHandlingResult.TransientFailure => StatusCode(StatusCodes.Status500InternalServerError),
                _ => BadRequest(),
            };
        }

        private static async Task<string?> ReadBoundedPayloadAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            if (request.ContentLength > MaxPayloadBytes)
            {
                return null;
            }

            using var buffered = new MemoryStream();
            var chunk = new byte[ReadChunkBytes];
            try
            {
                while (true)
                {
                    // Never ask for more than one byte past the limit.
                    var wanted = (int)Math.Min(chunk.Length, MaxPayloadBytes + 1L - buffered.Length);
                    var read = await request.Body.ReadAsync(chunk.AsMemory(0, wanted), cancellationToken);
                    if (read == 0)
                    {
                        break;
                    }

                    buffered.Write(chunk, 0, read);
                    if (buffered.Length > MaxPayloadBytes)
                    {
                        return null;
                    }
                }
            }
            catch (BadHttpRequestException exception) when (exception.StatusCode == StatusCodes.Status413PayloadTooLarge)
            {
                return null;
            }

            buffered.Position = 0;
            using var reader = new StreamReader(buffered);
            return await reader.ReadToEndAsync(cancellationToken);
        }
    }
}
