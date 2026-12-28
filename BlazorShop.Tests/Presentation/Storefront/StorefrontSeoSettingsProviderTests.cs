namespace BlazorShop.Tests.Presentation.Storefront
{
    using System.Net;
    using System.Net.Http.Json;

    using BlazorShop.Application.Options;
    using BlazorShop.Storefront.Services;
    using BlazorShop.Web.Shared.Models.Seo;

    using Microsoft.AspNetCore.Http;
    using Microsoft.Extensions.Caching.Memory;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.Options;

    using Xunit;

    public sealed class StorefrontSeoSettingsProviderTests
    {
        [Fact]
        public async Task ARefusedRefresh_KeepsTheLastGoodSettings_AndIsRetried()
        {
            using var cache = new MemoryCache(new MemoryCacheOptions());
            var api = new SettingsApi { SiteName = "Configured shop" };
            using var client = new HttpClient(api) { BaseAddress = new Uri("http://api:8080/api/") };
            var provider = new StorefrontSeoSettingsProvider(
                new StorefrontApiClient(client),
                new ConfigurationBuilder().Build(),
                cache,
                new HttpContextAccessor(),
                Options.Create(new DemoOptions()));

            // Before any success only the built-in defaults exist.
            Assert.Equal("BlazorShop", (await provider.GetAsync())!.SiteName);
            cache.Remove("storefront-seo-settings");
            api.Status = HttpStatusCode.OK;
            Assert.Equal("Configured shop", (await provider.GetAsync())!.SiteName);

            cache.Remove("storefront-seo-settings");
            api.Status = HttpStatusCode.TooManyRequests;
            Assert.Equal("Configured shop", (await provider.GetAsync())!.SiteName);

            cache.Remove("storefront-seo-settings");
            api.Status = HttpStatusCode.OK;
            api.SiteName = "Renamed shop";
            Assert.Equal("Renamed shop", (await provider.GetAsync())!.SiteName);
        }

        private sealed class SettingsApi : HttpMessageHandler
        {
            public HttpStatusCode Status { get; set; } = HttpStatusCode.TooManyRequests;

            public string SiteName { get; set; } = string.Empty;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(new HttpResponseMessage(Status) { Content = JsonContent.Create(new GetSeoSettings { SiteName = SiteName }) });
        }
    }
}
