namespace BlazorShop.Tests.Presentation.Services
{
    using System.Net;
    using System.Net.Http.Json;
    using System.Text.Json;

    using BlazorShop.Web.Shared.Helper;
    using BlazorShop.Web.Shared.Helper.Contracts;
    using BlazorShop.Web.Shared.Models;
    using BlazorShop.Web.Shared.Models.Admin.PaymentEvents;
    using BlazorShop.Web.Shared.Services;

    using Moq;

    using Xunit;

    public class AdminPaymentEventServiceTests
    {
        private const string BaseAddress = "https://api.example.test/api/";

        [Fact]
        public async Task GetAsync_SendsStatusAndPaging_AndReadsThePage()
        {
            var eventId = Guid.NewGuid();
            var handler = new RecordingHandler(HttpStatusCode.OK, new
            {
                items = new[]
                {
                    new
                    {
                        id = eventId,
                        providerEventId = "evt_attention",
                        eventType = "checkout.session.completed",
                        outcome = "RequiresAttention",
                        orderReference = (string?)null,
                        failureReason = "Illegal payment transition Cancelled -> Paid.",
                        receivedOn = new DateTime(2026, 12, 18, 8, 0, 0, DateTimeKind.Utc),
                    },
                },
                pageNumber = 2,
                pageSize = 50,
                totalCount = 51,
            });

            var result = await CreateService(handler).GetAsync(AdminPaymentEventStatus.Resolved, page: 2, pageSize: 50);

            Assert.True(result.Success, result.Message);
            Assert.Equal(HttpMethod.Get, handler.Request!.Method);
            Assert.Equal($"{BaseAddress}admin/payment-events?status=resolved&page=2&pageSize=50", handler.Request.RequestUri!.ToString());
            var item = Assert.Single(result.Data!.Items);
            Assert.Equal(eventId, item.Id);
            Assert.Equal("evt_attention", item.ProviderEventId);
            Assert.Null(item.OrderReference);
            Assert.False(item.IsResolved);
            Assert.Equal(2, result.Data.TotalPages);
        }

        [Theory]
        [InlineData(null, 0, 1000, "status=unresolved&page=1&pageSize=100")]
        [InlineData(" All ", 3, 0, "status=all&page=3&pageSize=1")]
        public async Task GetAsync_NormalizesStatusAndClampsPaging(string? status, int page, int pageSize, string expectedQuery)
        {
            var handler = new RecordingHandler(HttpStatusCode.OK, new { items = Array.Empty<object>(), pageNumber = 1, pageSize = 20, totalCount = 0 });

            await CreateService(handler).GetAsync(status!, page, pageSize);

            Assert.Equal($"{BaseAddress}admin/payment-events?{expectedQuery}", handler.Request!.RequestUri!.ToString());
        }

        [Fact]
        public async Task GetCountAsync_ReadsTheUnresolvedCount()
        {
            var handler = new RecordingHandler(HttpStatusCode.OK, new { status = "unresolved", count = 3 });

            var result = await CreateService(handler).GetCountAsync();

            Assert.True(result.Success);
            Assert.Equal(3, result.Data!.Count);
            Assert.Equal($"{BaseAddress}admin/payment-events/count?status=unresolved", handler.Request!.RequestUri!.ToString());
        }

        [Fact]
        public async Task GetCountAsync_Failure_IsAFailedQueryNotAnException()
        {
            var handler = new RecordingHandler(HttpStatusCode.InternalServerError, null);

            var result = await CreateService(handler).GetCountAsync();

            Assert.False(result.Success);
            Assert.Null(result.Data);
        }

        [Fact]
        public async Task ResolveAsync_PostsTheNoteToTheResolveRoute_AndReturnsTheResolvedEvent()
        {
            var eventId = Guid.NewGuid();
            var handler = new RecordingHandler(HttpStatusCode.OK, new
            {
                success = true,
                message = "Payment event resolved.",
                payload = new { id = eventId, resolvedOn = DateTime.UtcNow, resolutionNote = "Refunded in Stripe." },
                responseType = 1, // the API serializes ServiceResponseType as a number
            });

            var result = await CreateService(handler).ResolveAsync(
                eventId,
                new ResolvePaymentEventRequest { ResolutionNote = "Refunded in Stripe." });

            Assert.True(result.Success);
            Assert.Equal("Payment event resolved.", result.Message);
            Assert.True(result.Payload!.IsResolved);
            Assert.Equal(HttpMethod.Post, handler.Request!.Method);
            Assert.Equal($"{BaseAddress}admin/payment-events/{eventId}/resolve", handler.Request.RequestUri!.ToString());
            using var body = JsonDocument.Parse(handler.RequestBody!);
            Assert.Equal("Refunded in Stripe.", body.RootElement.GetProperty("resolutionNote").GetString());
        }

        [Theory]
        [InlineData(HttpStatusCode.BadRequest, 2, "A resolution note is required.", ServiceResponseType.ValidationError)]
        [InlineData(HttpStatusCode.Conflict, 4, "Only payment events that require attention can be resolved.", ServiceResponseType.Conflict)]
        [InlineData(HttpStatusCode.NotFound, 3, "Payment event not found.", ServiceResponseType.NotFound)]
        public async Task ResolveAsync_ServerRejection_PropagatesTheServerReason(
            HttpStatusCode statusCode,
            int responseType,
            string reason,
            ServiceResponseType expected)
        {
            var handler = new RecordingHandler(statusCode, new { success = false, message = reason, responseType });

            var result = await CreateService(handler).ResolveAsync(Guid.NewGuid(), new ResolvePaymentEventRequest { ResolutionNote = "x" });

            Assert.False(result.Success);
            Assert.Equal(reason, result.Message);
            Assert.Equal(expected, result.ResponseType);
        }

        [Fact]
        public async Task ResolveAsync_ServerError_UsesTheDefaultMessage()
        {
            var handler = new RecordingHandler(HttpStatusCode.InternalServerError, null);

            var result = await CreateService(handler).ResolveAsync(Guid.NewGuid(), new ResolvePaymentEventRequest { ResolutionNote = "x" });

            Assert.False(result.Success);
            Assert.Equal("We couldn't resolve this payment event right now. Please try again.", result.Message);
        }

        private static AdminPaymentEventService CreateService(RecordingHandler handler)
        {
            var client = new HttpClient(handler) { BaseAddress = new Uri(BaseAddress) };
            var httpClientHelper = new Mock<IHttpClientHelper>();
            httpClientHelper.Setup(helper => helper.GetPrivateClientAsync()).ReturnsAsync(client);
            return new AdminPaymentEventService(httpClientHelper.Object, new ApiCallHelper());
        }

        private sealed class RecordingHandler(HttpStatusCode statusCode, object? body) : HttpMessageHandler
        {
            public HttpRequestMessage? Request { get; private set; }

            public string? RequestBody { get; private set; }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Request = request;
                RequestBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
                var response = new HttpResponseMessage(statusCode) { RequestMessage = request };
                if (body is not null)
                {
                    response.Content = JsonContent.Create(body);
                }

                return response;
            }
        }
    }
}
