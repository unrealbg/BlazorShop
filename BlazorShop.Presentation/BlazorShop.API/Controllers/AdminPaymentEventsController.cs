namespace BlazorShop.API.Controllers
{
    using System.Security.Claims;

    using BlazorShop.Application.DTOs;
    using BlazorShop.Application.DTOs.Admin.PaymentEvents;
    using BlazorShop.Application.Services.Contracts.Admin;

    using Microsoft.AspNetCore.Authorization;
    using Microsoft.AspNetCore.Mvc;

    /// <summary>Stripe events that require operator attention, and their manual resolution.</summary>
    [ApiController]
    [Authorize(Roles = "Admin")]
    [Route("api/admin/payment-events")]
    public class AdminPaymentEventsController : ControllerBase
    {
        private readonly IAdminPaymentEventService _paymentEventService;

        public AdminPaymentEventsController(IAdminPaymentEventService paymentEventService)
        {
            _paymentEventService = paymentEventService;
        }

        [HttpGet]
        public async Task<IActionResult> Get([FromQuery] AdminPaymentEventQueryDto query, CancellationToken cancellationToken)
        {
            var result = await _paymentEventService.GetAsync(query, cancellationToken);
            return result.Success ? Ok(result.Payload) : ToFailureResult(result);
        }

        [HttpGet("count")]
        public async Task<IActionResult> Count([FromQuery] string? status, CancellationToken cancellationToken)
        {
            var result = await _paymentEventService.CountAsync(status, cancellationToken);
            return result.Success ? Ok(result.Payload) : ToFailureResult(result);
        }

        [HttpPost("{id:guid}/resolve")]
        public async Task<IActionResult> Resolve(
            Guid id,
            [FromBody] ResolvePaymentEventRequest request,
            CancellationToken cancellationToken)
        {
            var result = await _paymentEventService.ResolveAsync(
                id,
                request,
                User.FindFirstValue(ClaimTypes.NameIdentifier),
                cancellationToken);
            return result.Success ? Ok(result) : ToFailureResult(result);
        }

        private IActionResult ToFailureResult<T>(ServiceResponse<T> result)
        {
            return result.ResponseType switch
            {
                ServiceResponseType.NotFound => NotFound(result),
                ServiceResponseType.Conflict => Conflict(result),
                _ => BadRequest(result),
            };
        }
    }
}
