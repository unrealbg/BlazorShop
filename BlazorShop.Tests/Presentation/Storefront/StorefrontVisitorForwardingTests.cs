namespace BlazorShop.Tests.Presentation.Storefront
{
    using System.Collections.Concurrent;
    using System.Net;

    using BlazorShop.Application.Options;
    using BlazorShop.Storefront.Services;
    using BlazorShop.Tests.TestUtilities;

    using Microsoft.AspNetCore.Hosting;
    using Microsoft.AspNetCore.Mvc.Testing;
    using Microsoft.AspNetCore.TestHost;
    using Microsoft.Extensions.DependencyInjection;

    using Xunit;

    public sealed class StorefrontVisitorForwardingTests
    {
        [Theory]
        // The Docker gateway is the shipped trusted proxy: the last hop, written by the edge, wins.
        [InlineData("172.30.0.1", "203.0.113.7", "203.0.113.7")]
        [InlineData("172.30.0.1", "192.0.2.1, 203.0.113.7", "203.0.113.7")]
        [InlineData("::ffff:172.30.0.1", "203.0.113.7", "203.0.113.7")]
        [InlineData("127.0.0.1", "2001:db8::7", "2001:db8::7")]
        [InlineData("172.30.0.1", null, "172.30.0.1")]
        // Any other peer cannot name a visitor.
        [InlineData("198.51.100.9", "203.0.113.7", "198.51.100.9")]
        [InlineData("172.30.0.77", "203.0.113.7", "172.30.0.77")]
        public async Task ApiReads_CarryTheVisitorSeenByTheTrustedProxy_NeverAForgedHeader(string peer, string? forwardedFor, string expected)
        {
            var api = new RecordingApi();
            await using var storefront = CreateStorefront(api);
            using var client = storefront.CreateClient();
            using var request = new HttpRequestMessage(HttpMethod.Get, "/");
            request.Headers.Add(PeerAddressStartupFilter.HeaderName, peer);
            request.Headers.Add(StorefrontVisitorHeader.Name, "192.0.2.200");
            if (forwardedFor is not null) request.Headers.Add("X-Forwarded-For", forwardedFor);

            using var response = await client.SendAsync(request);

            Assert.NotEmpty(api.Visitors);
            Assert.All(api.Visitors, visitor => Assert.Equal(expected, visitor));
        }

        [Fact]
        public async Task RefusedReadsOfOneVisitor_AreNotRetried_AndDoNotOpenTheSharedCircuit()
        {
            var api = new RecordingApi { Refused = "198.51.100.66" };
            await using var storefront = CreateStorefront(api);
            using var client = storefront.CreateClient();

            // Well over the 100 calls after which the standard circuit breaker evaluates its failure ratio.
            for (var attempt = 0; attempt < 150; attempt++)
            {
                using var refused = await client.SendAsync(FromEdge("/product/any", api.Refused));
                Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
            }

            Assert.Equal(150, api.Paths.Count(path => path.Contains("/products/slug/any", StringComparison.Ordinal)));
            var before = api.Visitors.Count;
            using var response = await client.SendAsync(FromEdge("/product/any", "203.0.113.7"));
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.True(api.Visitors.Count > before, "The other visitor's reads must still reach the API.");
        }

        private static HttpRequestMessage FromEdge(string path, string visitor)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add(PeerAddressStartupFilter.HeaderName, "172.30.0.1");
            request.Headers.Add("X-Forwarded-For", visitor);
            return request;
        }

        private static WebApplicationFactory<Program> CreateStorefront(RecordingApi api) =>
            new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Production");
                builder.UseSetting("Api:BaseUrl", "http://api:8080/api/");
                builder.UseSetting("ClientApp:BaseUrl", "https://account.example.test/");
                builder.UseSetting("PublicUrl:BaseUrl", "https://shop.example.test/");
                builder.ConfigureTestServices(services =>
                {
                    services.AddSingleton<IStartupFilter, PeerAddressStartupFilter>();
                    services.AddHttpClient<StorefrontApiClient>().ConfigurePrimaryHttpMessageHandler(() => api);
                });
            });

        private sealed class RecordingApi : HttpMessageHandler
        {
            public ConcurrentQueue<string> Visitors { get; } = new();

            public ConcurrentQueue<string> Paths { get; } = new();

            public string? Refused { get; init; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var visitor = Assert.Single(request.Headers.GetValues(StorefrontVisitorHeader.Name));
                Visitors.Enqueue(visitor);
                Paths.Enqueue(request.RequestUri!.AbsolutePath);
                return Task.FromResult(new HttpResponseMessage(visitor == Refused ? HttpStatusCode.TooManyRequests : HttpStatusCode.NotFound));
            }
        }
    }
}
