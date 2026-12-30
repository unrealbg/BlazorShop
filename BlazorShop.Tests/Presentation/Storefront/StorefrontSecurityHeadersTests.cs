namespace BlazorShop.Tests.Presentation.Storefront
{
    using System.Net;

    using BlazorShop.Storefront.Services;
    using BlazorShop.Tests.TestUtilities;

    using Microsoft.AspNetCore.Hosting;
    using Microsoft.AspNetCore.Mvc.Testing;
    using Microsoft.AspNetCore.TestHost;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.DependencyInjection.Extensions;

    using Polly.CircuitBreaker;

    using Xunit;

    public sealed class StorefrontSecurityHeadersTests
    {
        private const string Hsts = "Strict-Transport-Security";
        private const string TrustedProxy = "172.30.0.1";
        private const string PublicOrigin = "http://shop.example.test";

        // The API is down in every test, so the catalog and the sitemap give the two kinds of 503.
        [Theory]
        [InlineData("GET", "/about-us", HttpStatusCode.OK)]
        [InlineData("GET", "/css/storefront.css", HttpStatusCode.OK)]
        [InlineData("GET", "/robots.txt", HttpStatusCode.OK)]
        [InlineData("GET", "/signin", HttpStatusCode.Redirect)]
        [InlineData("GET", "/no-such-page", HttpStatusCode.NotFound)]
        [InlineData("GET", "/css/no-such-file.css", HttpStatusCode.NotFound)]
        [InlineData("DELETE", "/about-us", HttpStatusCode.MethodNotAllowed)]
        [InlineData("GET", "/catalog", HttpStatusCode.ServiceUnavailable)]
        [InlineData("GET", "/sitemap.xml", HttpStatusCode.ServiceUnavailable)]
        public async Task EveryResponse_CarriesTheSecurityHeadersOnce(string method, string path, HttpStatusCode expectedStatus)
        {
            await using var storefront = CreateStorefront();
            using var client = CreateClient(storefront);
            using var request = new HttpRequestMessage(new HttpMethod(method), PublicOrigin + path);

            using var response = await client.SendAsync(request);

            Assert.Equal(expectedStatus, response.StatusCode);
            AssertHeader(response, "X-Content-Type-Options", "nosniff");
            AssertHeader(response, "X-Frame-Options", "DENY");
            AssertHeader(response, "Referrer-Policy", "strict-origin-when-cross-origin");
            AssertHeader(response, "Permissions-Policy", "camera=(), geolocation=(), microphone=(), payment=(), usb=()");
        }

        [Theory]
        [InlineData("/about-us", HttpStatusCode.OK)]
        [InlineData("/css/storefront.css", HttpStatusCode.OK)]
        [InlineData("/signin", HttpStatusCode.Redirect)]
        [InlineData("/no-such-page", HttpStatusCode.NotFound)]
        [InlineData("/catalog", HttpStatusCode.ServiceUnavailable)]
        public async Task HttpsBehindTheTrustedProxy_SendsHstsForThisHostOnly(string path, HttpStatusCode expectedStatus)
        {
            await using var storefront = CreateStorefront();

            using var response = await GetAsync(storefront, PublicOrigin + path, TrustedProxy, "https");

            Assert.Equal(expectedStatus, response.StatusCode);
            AssertHeader(response, Hsts, "max-age=31536000");
        }

        [Theory]
        // A peer that is not a configured proxy cannot claim HTTPS.
        [InlineData(PublicOrigin, "198.51.100.9", "https")]
        [InlineData(PublicOrigin, "172.30.0.77", "https")]
        // Plain HTTP, with and without a word from the proxy.
        [InlineData(PublicOrigin, TrustedProxy, null)]
        [InlineData(PublicOrigin, TrustedProxy, "http")]
        // Local hosts, even over HTTPS.
        [InlineData("http://localhost", TrustedProxy, "https")]
        [InlineData("http://127.0.0.1", TrustedProxy, "https")]
        [InlineData("http://[::1]", TrustedProxy, "https")]
        public async Task UntrustedProxyPlainHttpOrLocalHost_SendsNoHsts(string origin, string peer, string? forwardedProto)
        {
            await using var storefront = CreateStorefront();

            using var response = await GetAsync(storefront, origin + "/about-us", peer, forwardedProto);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.False(response.Headers.Contains(Hsts));
            AssertHeader(response, "X-Content-Type-Options", "nosniff");
        }

        [Fact]
        public async Task Development_SendsNoHsts()
        {
            await using var storefront = CreateStorefront("Development");

            using var response = await GetAsync(storefront, PublicOrigin + "/about-us", TrustedProxy, "https");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.False(response.Headers.Contains(Hsts));
            AssertHeader(response, "X-Content-Type-Options", "nosniff");
        }

        private static void AssertHeader(HttpResponseMessage response, string name, string expected)
        {
            Assert.True(response.Headers.TryGetValues(name, out var values), $"{name} is missing.");
            Assert.Equal(expected, Assert.Single(values));
        }

        private static async Task<HttpResponseMessage> GetAsync(
            WebApplicationFactory<Program> storefront, string url, string peer, string? forwardedProto)
        {
            using var client = CreateClient(storefront);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Add(PeerAddressStartupFilter.HeaderName, peer);
            request.Headers.Add("X-Forwarded-For", "203.0.113.7");
            if (forwardedProto is not null) request.Headers.Add("X-Forwarded-Proto", forwardedProto);

            return await client.SendAsync(request);
        }

        private static HttpClient CreateClient(WebApplicationFactory<Program> storefront) =>
            storefront.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        private static WebApplicationFactory<Program> CreateStorefront(string environment = "Production") =>
            new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment(environment);
                builder.UseSetting("Api:BaseUrl", "http://api:8080/api/");
                builder.UseSetting("ClientApp:BaseUrl", "https://account.example.test/");
                builder.UseSetting("PublicUrl:BaseUrl", "https://shop.example.test/");
                builder.ConfigureTestServices(services =>
                {
                    services.AddSingleton<IStartupFilter, PeerAddressStartupFilter>();
                    services.RemoveAll<StorefrontApiClient>();
                    services.AddTransient(_ => new StorefrontApiClient(
                        new HttpClient(new UnavailableApi()) { BaseAddress = new Uri("https://api.example.test/api/") }));
                });
            });

        private sealed class UnavailableApi : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromException<HttpResponseMessage>(new BrokenCircuitException());
        }
    }
}
