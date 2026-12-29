namespace BlazorShop.Tests.Presentation.Storefront
{
    using System.Net;

    using BlazorShop.Storefront.Services;

    using Microsoft.AspNetCore.Hosting;
    using Microsoft.AspNetCore.Mvc.Testing;
    using Microsoft.AspNetCore.TestHost;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.DependencyInjection.Extensions;

    using Polly.CircuitBreaker;
    using Polly.Timeout;

    using Xunit;

    public class StorefrontOpenCircuitTests
    {
        private static readonly string[] CatalogRoutes = ["/", "/catalog", "/product/runner", "/category/shoes", "/new-releases", "/todays-deals"];
        private static readonly string[] StaticRoutes = ["/about-us", "/faq", "/customer-service", "/my-cart"];

        [Theory]
        [InlineData(typeof(BrokenCircuitException))]
        [InlineData(typeof(TimeoutRejectedException))]
        public async Task ResilienceRejection_Gives503OnCatalogRoutesAnd200OnStaticRoutes(Type rejection)
        {
            await using var storefront = new StorefrontFactory(services =>
            {
                services.RemoveAll<StorefrontApiClient>();
                services.AddTransient(_ => CreateClient((Exception)Activator.CreateInstance(rejection)!));
            });
            using var client = storefront.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

            await AssertRoutesAsync(client);
        }

        // The real pipeline of Program.cs: only the network is replaced, and it refuses every connection.
        [Fact]
        public async Task RealCircuit_OpenedByAnApiOutage_NeverGives500()
        {
            var transport = new RefusingTransport();
            await using var storefront = new StorefrontFactory(services =>
                services.AddHttpClient<StorefrontApiClient>().ConfigurePrimaryHttpMessageHandler(() => transport));
            using var client = storefront.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

            var statuses = await Task.WhenAll(Enumerable.Range(0, 160).Select(async page =>
            {
                using var response = await client.GetAsync($"/category/outage-{page}");
                return response.StatusCode;
            }));
            Assert.All(statuses, status => Assert.Equal(HttpStatusCode.ServiceUnavailable, status));

            var reached = transport.Requests;
            await AssertRoutesAsync(client);
            // At most the single trial request of a half-open circuit: the breaker, not the network, answered.
            Assert.InRange(transport.Requests - reached, 0, 1);
        }

        [Fact]
        public async Task OtherExceptions_StillPropagate()
        {
            var api = CreateClient(new InvalidOperationException("A genuine bug."));

            await Assert.ThrowsAsync<InvalidOperationException>(() => api.GetPublishedCategoriesAsync());
            await Assert.ThrowsAsync<InvalidOperationException>(() => api.GetPublishedProductBySlugAsync("runner"));
        }

        private static async Task AssertRoutesAsync(HttpClient client)
        {
            foreach (var route in CatalogRoutes)
            {
                using var response = await client.GetAsync(route);
                Assert.True(response.StatusCode == HttpStatusCode.ServiceUnavailable, $"{route}: {response.StatusCode}");
                Assert.Equal(TimeSpan.FromSeconds(600), response.Headers.RetryAfter?.Delta);
                Assert.Contains("temporarily unavailable", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
            }

            foreach (var route in StaticRoutes)
            {
                using var response = await client.GetAsync(route);
                Assert.True(response.StatusCode == HttpStatusCode.OK, $"{route}: {response.StatusCode}");
                Assert.Null(response.Headers.RetryAfter);
            }
        }

        private static StorefrontApiClient CreateClient(Exception exception) =>
            new(new HttpClient(new ThrowingTransport(exception)) { BaseAddress = new Uri("https://api.example.test/api/") });

        private sealed class StorefrontFactory(Action<IServiceCollection> configure) : WebApplicationFactory<global::Program>
        {
            protected override void ConfigureWebHost(IWebHostBuilder builder)
            {
                builder.UseEnvironment("Production");
                builder.UseSetting("Api:BaseUrl", "http://api:8080/api/");
                builder.UseSetting("ClientApp:BaseUrl", "https://account.example.test/");
                builder.UseSetting("PublicUrl:BaseUrl", "https://shop.example.test/");
                builder.ConfigureTestServices(configure);
            }
        }

        private sealed class ThrowingTransport(Exception exception) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromException<HttpResponseMessage>(exception);
        }

        private sealed class RefusingTransport : HttpMessageHandler
        {
            private int _requests;

            public int Requests => Volatile.Read(ref _requests);

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref _requests);
                return Task.FromException<HttpResponseMessage>(new HttpRequestException("Connection refused."));
            }
        }
    }
}
