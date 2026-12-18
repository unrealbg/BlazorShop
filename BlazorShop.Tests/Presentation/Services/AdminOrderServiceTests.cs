namespace BlazorShop.Tests.Presentation.Services
{
    using System.Net;
    using System.Net.Http.Json;

    using BlazorShop.Web.Shared.Helper;
    using BlazorShop.Web.Shared.Helper.Contracts;
    using BlazorShop.Web.Shared.Models;
    using BlazorShop.Web.Shared.Models.Payment;
    using BlazorShop.Web.Shared.Services;

    using Moq;

    using Xunit;

    public class AdminOrderServiceTests
    {
        [Fact]
        public async Task CancelOrderAsync_PostsWithoutABodyToTheCancelRoute_AndReturnsTheCancelledOrder()
        {
            var orderId = Guid.NewGuid();
            var handler = new RecordingHandler(HttpStatusCode.OK, new
            {
                success = true,
                message = "Order cancelled and reserved stock released.",
                payload = new { id = orderId, paymentStatus = "Cancelled", orderStatus = "Cancelled" },
                responseType = 1, // the API serializes ServiceResponseType as a number
            });
            var service = CreateService(handler);

            var result = await service.CancelOrderAsync(orderId);

            Assert.True(result.Success);
            Assert.Equal("Order cancelled and reserved stock released.", result.Message);
            Assert.Equal("Cancelled", result.Payload!.PaymentStatus);
            Assert.Equal(HttpMethod.Post, handler.Request!.Method);
            Assert.Equal($"https://api.example.test/api/admin/orders/{orderId}/cancel", handler.Request.RequestUri!.ToString());
            Assert.Null(handler.Request.Content);
        }

        [Fact]
        public async Task CancelOrderAsync_Conflict_PropagatesTheServerReason()
        {
            const string reason = "Stripe confirmed this order was already paid. The order has been marked as Paid and cannot be cancelled.";
            var handler = new RecordingHandler(HttpStatusCode.Conflict, new
            {
                success = false,
                message = reason,
                responseType = 4,
            });
            var service = CreateService(handler);

            var result = await service.CancelOrderAsync(Guid.NewGuid());

            Assert.False(result.Success);
            Assert.Equal(reason, result.Message);
            Assert.Equal(ServiceResponseType.Conflict, result.ResponseType);
        }

        [Fact]
        public async Task CancelOrderAsync_ServerError_UsesTheDefaultMessage()
        {
            var handler = new RecordingHandler(HttpStatusCode.InternalServerError, null);
            var service = CreateService(handler);

            var result = await service.CancelOrderAsync(Guid.NewGuid());

            Assert.False(result.Success);
            Assert.Equal("We couldn't cancel this order right now. Please try again.", result.Message);
        }

        private static AdminOrderService CreateService(RecordingHandler handler)
        {
            var client = new HttpClient(handler) { BaseAddress = new Uri("https://api.example.test/api/") };
            var httpClientHelper = new Mock<IHttpClientHelper>();
            httpClientHelper.Setup(helper => helper.GetPrivateClientAsync()).ReturnsAsync(client);
            return new AdminOrderService(httpClientHelper.Object, new ApiCallHelper());
        }

        private sealed class RecordingHandler(HttpStatusCode statusCode, object? body) : HttpMessageHandler
        {
            public HttpRequestMessage? Request { get; private set; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Request = request;
                var response = new HttpResponseMessage(statusCode) { RequestMessage = request };
                if (body is not null)
                {
                    response.Content = JsonContent.Create(body);
                }

                return Task.FromResult(response);
            }
        }
    }
}
