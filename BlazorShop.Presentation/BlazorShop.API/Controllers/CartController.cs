namespace BlazorShop.API.Controllers
{
    using System.Security.Claims;

    using BlazorShop.API.RateLimiting;
    using BlazorShop.Application.DTOs;
    using BlazorShop.Application.DTOs.Payment;
    using BlazorShop.Application.Services.Contracts.Payment;
    using BlazorShop.Domain.Contracts.Payment;

    using Microsoft.AspNetCore.Authorization;
    using Microsoft.AspNetCore.Mvc;

    [Route("api/[controller]")]
    [ApiController]
    public class CartController : ControllerBase
    {
        private readonly ICheckoutOrchestrator _checkoutOrchestrator;
        private readonly IOrderQueryService _orderQueryService;

        // Admin order listing and fulfillment changes live in AdminOrdersController, which pages
        // results and writes the admin audit log.
        public CartController(
            ICheckoutOrchestrator checkoutOrchestrator,
            IOrderQueryService orderQueryService)
        {
            _checkoutOrchestrator = checkoutOrchestrator;
            _orderQueryService = orderQueryService;
        }

        /// <summary>
        /// Get all products in the cart
        /// </summary>
        /// <param name="checkout">The checkout object </param>
        /// <returns>The products in the cart </returns>
        [HttpPost("checkout")]
        [Authorize(Roles = "User")]
        [UserRateLimit(UserRateLimitPolicies.Checkout)]
        public async Task<IActionResult> Checkout(
            Checkout checkout,
            [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
            CancellationToken cancellationToken)
        {
            var userId = this.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;

            if (string.IsNullOrWhiteSpace(userId))
            {
                return this.Unauthorized("User ID is invalid or not found.");
            }

            if (string.IsNullOrWhiteSpace(idempotencyKey)
                || !Guid.TryParse(idempotencyKey, out var normalizedKey)
                || normalizedKey == Guid.Empty)
            {
                return this.BadRequest(new ServiceResponse<CheckoutResult>(
                    false,
                    "A non-empty GUID Idempotency-Key header is required.")
                {
                    ResponseType = ServiceResponseType.ValidationError,
                });
            }

            var result = await _checkoutOrchestrator.CheckoutAsync(
                checkout,
                userId,
                normalizedKey,
                cancellationToken);
            if (result.IsReplay)
            {
                this.Response.Headers["Idempotency-Replayed"] = "true";
            }

            return result.Status switch
            {
                CheckoutExecutionStatus.Succeeded => this.Ok(result.Response),
                CheckoutExecutionStatus.BadRequest => this.BadRequest(result.Response),
                CheckoutExecutionStatus.Conflict or CheckoutExecutionStatus.InProgress =>
                    this.Conflict(result.Response),
                _ => this.StatusCode(StatusCodes.Status500InternalServerError),
            };
        }

        /// <summary>
        /// Get orders for the logged-in user (real Orders)
        /// </summary>
        /// <returns>The orders for the user</returns>
        [HttpGet("user/orders")]
        [Authorize(Roles = "User, Admin")]
        public async Task<IActionResult> GetUserOrders()
        {
            // Извличане на userId от токена
            var userId = this.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;

            if (string.IsNullOrEmpty(userId))
            {
                return this.Unauthorized("User ID is invalid or not found.");
            }

            var result = await _orderQueryService.GetOrdersForUserAsync(userId);
            return this.Ok(result);
        }
    }
}
