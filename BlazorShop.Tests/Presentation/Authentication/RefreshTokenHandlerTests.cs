namespace BlazorShop.Tests.Presentation.Authentication
{
    using System.Net;
    using System.Net.Http.Headers;
    using System.Net.Http.Json;
    using System.Text;

    using BlazorShop.Web.Authentication.Providers;
    using BlazorShop.Web.Shared;
    using BlazorShop.Web.Shared.Models;

    using Moq;

    using Xunit;

    public class RefreshTokenHandlerTests
    {
        [Fact]
        public async Task SendAsync_WhenRefreshSucceeds_RetriesRequestWithNewToken_AndNotifiesAuthState()
        {
            const string refreshedToken = "refreshed-token";

            var sessionRefresher = new Mock<IAuthenticationSessionRefresher>();
            sessionRefresher
                .Setup(service => service.TryRefreshAsync(It.IsAny<string?>(), false))
                .ReturnsAsync(new LoginResponse(true, "Token revived successfully.", refreshedToken));
            var innerHandler = new RecordingHandler(HttpStatusCode.Unauthorized, HttpStatusCode.OK);

            using var client = CreateClient(sessionRefresher.Object, innerHandler);

            var request = new HttpRequestMessage(HttpMethod.Get, "https://example.test/api/orders");
            request.Headers.Authorization = new AuthenticationHeaderValue(Constant.Authentication.Type, "expired-token");

            var response = await client.SendAsync(request);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(2, innerHandler.CallCount);
            Assert.Equal("Bearer expired-token", innerHandler.AuthorizationHeaders[0]);
            Assert.Equal($"Bearer {refreshedToken}", innerHandler.AuthorizationHeaders[1]);
            sessionRefresher.Verify(service => service.TryRefreshAsync(It.IsAny<string?>(), false), Times.Once);
        }

        [Fact]
        public async Task SendAsync_WhenRefreshFails_ClearsToken_AndNotifiesAuthStateWithoutRetry()
        {
            var sessionRefresher = new Mock<IAuthenticationSessionRefresher>();
            sessionRefresher
                .Setup(service => service.TryRefreshAsync(It.IsAny<string?>(), false))
                .ReturnsAsync((LoginResponse?)null);
            var innerHandler = new RecordingHandler(HttpStatusCode.Unauthorized);

            using var client = CreateClient(sessionRefresher.Object, innerHandler);

            var request = new HttpRequestMessage(HttpMethod.Get, "https://example.test/api/orders");
            request.Headers.Authorization = new AuthenticationHeaderValue(Constant.Authentication.Type, "expired-token");

            var response = await client.SendAsync(request);

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal(1, innerHandler.CallCount);
            sessionRefresher.Verify(service => service.TryRefreshAsync(It.IsAny<string?>(), false), Times.Once);
        }

        [Fact]
        public async Task SendAsync_PostWithJsonContent_RetriesOnce_WithNewToken_IdempotencyKeyAndBody()
        {
            var sessionRefresher = CreateSuccessfulRefresher();
            var innerHandler = new RecordingHandler(HttpStatusCode.Unauthorized, HttpStatusCode.OK);
            using var client = CreateClient(sessionRefresher.Object, innerHandler);
            var idempotencyKey = Guid.NewGuid().ToString("D");
            var request = CreateAuthorizedRequest(HttpMethod.Post, "https://example.test/api/cart/checkout");
            request.Content = JsonContent.Create(new { paymentMethodId = "card", quantity = 2 });
            request.Headers.Add("Idempotency-Key", idempotencyKey);

            var response = await client.SendAsync(request);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(2, innerHandler.CallCount);
            Assert.Equal(["Bearer expired-token", $"Bearer {RefreshedToken}"], innerHandler.AuthorizationHeaders);
            Assert.Equal([idempotencyKey, idempotencyKey], innerHandler.IdempotencyKeys);
            Assert.Equal("{\"paymentMethodId\":\"card\",\"quantity\":2}", innerHandler.Bodies[0]);
            Assert.Equal(innerHandler.Bodies[0], innerHandler.Bodies[1]);
            Assert.True(innerHandler.Responses[0].IsContentDisposed, "The rejected 401 response must be disposed before the retry.");
            sessionRefresher.Verify(service => service.TryRefreshAsync("expired-token", false), Times.Once);
        }

        [Theory]
        [InlineData("json")]
        [InlineData("string")]
        [InlineData("bytes")]
        public async Task SendAsync_PutWithReplayableContent_RetriesOnce(string contentKind)
        {
            var sessionRefresher = CreateSuccessfulRefresher();
            var innerHandler = new RecordingHandler(HttpStatusCode.Unauthorized, HttpStatusCode.NoContent);
            using var client = CreateClient(sessionRefresher.Object, innerHandler);
            var request = CreateAuthorizedRequest(HttpMethod.Put, "https://example.test/api/admin/inventory/product/1");
            request.Content = contentKind switch
            {
                "json" => JsonContent.Create(new { quantity = 7 }),
                "string" => new StringContent("{\"quantity\":7}", Encoding.UTF8, "application/json"),
                _ => new ByteArrayContent(Encoding.UTF8.GetBytes("{\"quantity\":7}")),
            };

            var response = await client.SendAsync(request);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal(2, innerHandler.CallCount);
            Assert.Equal($"Bearer {RefreshedToken}", innerHandler.AuthorizationHeaders[1]);
            Assert.Equal("{\"quantity\":7}", innerHandler.Bodies[0]);
            Assert.Equal(innerHandler.Bodies[0], innerHandler.Bodies[1]);
            sessionRefresher.Verify(service => service.TryRefreshAsync(It.IsAny<string?>(), false), Times.Once);
        }

        [Theory]
        [InlineData("multipart")]
        [InlineData("stream")]
        public async Task SendAsync_PostWithStreamBackedContent_DoesNotRetry_ReturnsOriginal401(string contentKind)
        {
            var sessionRefresher = CreateSuccessfulRefresher();
            var innerHandler = new RecordingHandler(HttpStatusCode.Unauthorized, HttpStatusCode.OK);
            using var client = CreateClient(sessionRefresher.Object, innerHandler);
            var request = CreateAuthorizedRequest(HttpMethod.Post, "https://example.test/api/upload/image");
            var fileContent = new StreamContent(new MemoryStream([0x89, 0x50, 0x4E, 0x47]));
            if (contentKind == "multipart")
            {
                var multipart = new MultipartFormDataContent();
                multipart.Add(fileContent, "File", "image.png");
                request.Content = multipart;
            }
            else
            {
                request.Content = fileContent;
            }

            var response = await client.SendAsync(request);

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Same(innerHandler.Responses[0], response);
            Assert.Equal(1, innerHandler.CallCount);
            // The session is still refreshed so the user's next attempt succeeds.
            sessionRefresher.Verify(service => service.TryRefreshAsync("expired-token", false), Times.Once);
        }

        [Fact]
        public async Task SendAsync_RetriedPostStillUnauthorized_DoesNotRetryAgain()
        {
            var sessionRefresher = CreateSuccessfulRefresher();
            var innerHandler = new RecordingHandler(HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.OK);
            using var client = CreateClient(sessionRefresher.Object, innerHandler);
            var request = CreateAuthorizedRequest(HttpMethod.Post, "https://example.test/api/authentication/change-password");
            request.Content = JsonContent.Create(new { currentPassword = "old" });

            var response = await client.SendAsync(request);

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal(2, innerHandler.CallCount);
            sessionRefresher.Verify(service => service.TryRefreshAsync(It.IsAny<string?>(), false), Times.Once);
        }

        [Theory]
        [InlineData("https://example.test/api/authentication/login")]
        [InlineData("https://example.test/api/authentication/refresh-token")]
        [InlineData("https://example.test/api/authentication/logout/")]
        [InlineData("https://example.test/api/authentication/refresh-token?retry=1")]
        [InlineData("https://example.test/api/authentication/change-email/confirm")]
        public async Task SendAsync_AuthenticationCredentialEndpoint_NeverRefreshesOrRetries(string url)
        {
            var sessionRefresher = CreateSuccessfulRefresher();
            var innerHandler = new RecordingHandler(HttpStatusCode.Unauthorized, HttpStatusCode.OK);
            using var client = CreateClient(sessionRefresher.Object, innerHandler);
            var request = CreateAuthorizedRequest(HttpMethod.Post, url);

            var response = await client.SendAsync(request);

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal(1, innerHandler.CallCount);
            sessionRefresher.Verify(service => service.TryRefreshAsync(It.IsAny<string?>(), It.IsAny<bool>()), Times.Never);
        }

        private const string RefreshedToken = "refreshed-token";

        private static Mock<IAuthenticationSessionRefresher> CreateSuccessfulRefresher()
        {
            var sessionRefresher = new Mock<IAuthenticationSessionRefresher>();
            sessionRefresher
                .Setup(service => service.TryRefreshAsync(It.IsAny<string?>(), false))
                .ReturnsAsync(new LoginResponse(true, "Token revived successfully.", RefreshedToken));
            return sessionRefresher;
        }

        private static HttpRequestMessage CreateAuthorizedRequest(HttpMethod method, string url)
        {
            var request = new HttpRequestMessage(method, url);
            request.Headers.Authorization = new AuthenticationHeaderValue(Constant.Authentication.Type, "expired-token");
            return request;
        }

        private static HttpClient CreateClient(
            IAuthenticationSessionRefresher sessionRefresher,
            RecordingHandler innerHandler)
        {
            var refreshHandler = new RefreshTokenHandler(sessionRefresher)
            {
                InnerHandler = innerHandler,
            };

            return new HttpClient(refreshHandler);
        }

        private sealed class RecordingHandler : HttpMessageHandler
        {
            private readonly Queue<HttpStatusCode> _responses;

            public RecordingHandler(params HttpStatusCode[] responses)
            {
                _responses = new Queue<HttpStatusCode>(responses);
            }

            public int CallCount { get; private set; }

            public List<string?> AuthorizationHeaders { get; } = [];

            public List<string?> IdempotencyKeys { get; } = [];

            public List<string?> Bodies { get; } = [];

            public List<TrackedResponse> Responses { get; } = [];

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                CallCount++;
                AuthorizationHeaders.Add(request.Headers.Authorization?.ToString());
                IdempotencyKeys.Add(request.Headers.TryGetValues("Idempotency-Key", out var keys) ? keys.Single() : null);
                Bodies.Add(request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken));

                var statusCode = _responses.Count > 0
                    ? _responses.Dequeue()
                    : HttpStatusCode.OK;

                var response = new TrackedResponse(statusCode)
                {
                    RequestMessage = request,
                };
                Responses.Add(response);
                return response;
            }
        }

        private sealed class TrackedResponse : HttpResponseMessage
        {
            private readonly TrackingContent _content = new();

            public TrackedResponse(HttpStatusCode statusCode)
                : base(statusCode)
            {
                Content = _content;
            }

            public bool IsContentDisposed => _content.IsDisposed;
        }

        private sealed class TrackingContent : ByteArrayContent
        {
            public TrackingContent()
                : base([])
            {
            }

            public bool IsDisposed { get; private set; }

            protected override void Dispose(bool disposing)
            {
                IsDisposed = true;
                base.Dispose(disposing);
            }
        }
    }
}