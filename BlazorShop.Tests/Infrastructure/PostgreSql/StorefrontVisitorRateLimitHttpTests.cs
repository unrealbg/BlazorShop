namespace BlazorShop.Tests.Infrastructure.PostgreSql;

using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;

using BlazorShop.API.RateLimiting;
using BlazorShop.Application.Options;
using BlazorShop.Domain.Entities;
using BlazorShop.Storefront.Services;
using BlazorShop.Tests.TestUtilities;

using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using Xunit;

using ApiProgram = BlazorShop.API.Program;
using StorefrontProgram = global::Program;

/// <summary>
/// Runs the real API and Storefront pipelines with their shipped limits (60, 5 and 300 a minute) in
/// the production topology: edge proxy, Docker gateway, then Web nginx or the storefront, then API.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
public sealed class StorefrontVisitorRateLimitHttpTests(PostgreSqlFixture database) : IAsyncLifetime
{
    private const string Gateway = "172.30.0.1";
    private const string Nginx = "172.30.0.10";
    private const string StorefrontPeer = "172.30.0.5";
    private const string CatalogPath = "/api/public/catalog/categories";
    private const string LoginPath = "/api/authentication/login";

    public Task InitializeAsync() => database.ResetDatabaseAsync();

    public Task DisposeAsync() => database.ResetDatabaseAsync();

    [Fact]
    public async Task DistinctStorefrontVisitors_DoNotShareABucket_AndOneVisitorIsStillLimited()
    {
        await using var api = new ApiHost(database.ConnectionString);
        using var client = api.CreateClient();

        for (var visitor = 1; visitor <= 5; visitor++)
        {
            Assert.Equal(60, await CountAllowedAsync(client, 60, _ => FromStorefront($"203.0.113.{visitor}")));
        }

        // The fifth visitor has 240 reads left, then only that visitor is refused.
        Assert.Equal(240, await CountAllowedAsync(client, 245, _ => FromStorefront("203.0.113.5")));
        await AssertTooManyRequestsAsync(client, FromStorefront("203.0.113.5"));
        Assert.Equal(1, await CountAllowedAsync(client, 1, _ => FromStorefront("203.0.113.6")));
    }

    [Theory]
    // Through Web nginx, which appends the gateway to whatever chain it received.
    [InlineData(Nginx, "198.51.100.7, " + Gateway)]
    // The caller prepends forged hops, including the storefront's own address.
    [InlineData(Nginx, StorefrontPeer + ", 198.51.100.7, " + Gateway)]
    // The forged chain makes the forwarded address equal the storefront; the TCP peer still is not.
    [InlineData(Nginx, StorefrontPeer + ", " + Gateway)]
    // Straight to the API, from the host or from another container.
    [InlineData(Gateway, null)]
    [InlineData("172.30.0.77", null)]
    [InlineData("198.51.100.8", "203.0.113.9")]
    public async Task ExternalCaller_ForgingHeaders_StaysWithinPublicApiAndAuthApi(string peer, string? forwardedFor)
    {
        await using var api = new ApiHost(database.ConnectionString);
        using var client = api.CreateClient();
        HttpRequestMessage Forged(int attempt, HttpMethod method, string path)
        {
            var request = Request(method, path, peer);
            if (forwardedFor is not null) request.Headers.Add("X-Forwarded-For", forwardedFor);
            // A new visitor on every request, as an attacker looking for fresh buckets would send.
            request.Headers.Add(StorefrontVisitorHeader.Name, $"203.0.113.{attempt % 250}");
            request.Headers.Add("X-Real-IP", $"203.0.113.{attempt % 250}");
            request.Headers.Add("Forwarded", $"for=203.0.113.{attempt % 250}");
            if (method == HttpMethod.Post) request.Content = JsonContent.Create(new { email = "nobody@example.test", password = "Wrong-password-1!" });
            return request;
        }

        Assert.Equal(60, await CountAllowedAsync(client, 70, attempt => Forged(attempt, HttpMethod.Get, CatalogPath)));
        await AssertTooManyRequestsAsync(client, Forged(71, HttpMethod.Get, CatalogPath));

        Assert.Equal(5, await CountAllowedAsync(client, 10, attempt => Forged(attempt, HttpMethod.Post, LoginPath)));
        await AssertTooManyRequestsAsync(client, Forged(11, HttpMethod.Post, LoginPath));
    }

    [Fact]
    public async Task AuthApi_IgnoresTheVisitor_EvenOnAStorefrontConnection()
    {
        await using var api = new ApiHost(database.ConnectionString);
        using var client = api.CreateClient();
        HttpRequestMessage Login(int attempt)
        {
            var request = Request(HttpMethod.Post, LoginPath, StorefrontPeer);
            request.Headers.Add(StorefrontVisitorHeader.Name, $"203.0.113.{attempt}");
            request.Content = JsonContent.Create(new { email = "nobody@example.test", password = "Wrong-password-1!" });
            return request;
        }

        Assert.Equal(5, await CountAllowedAsync(client, 10, Login));
        await AssertTooManyRequestsAsync(client, Login(11));
    }

    [Fact]
    public async Task UnresolvedStorefrontHost_FailsClosedToTheSharedBucket()
    {
        await using var api = new ApiHost(database.ConnectionString, storefrontAddress: null);
        using var client = api.CreateClient();

        Assert.Equal(60, await CountAllowedAsync(client, 65, attempt => FromStorefront($"203.0.113.{attempt}")));
        await AssertTooManyRequestsAsync(client, FromStorefront("203.0.113.200"));
    }

    [Fact]
    public async Task ServerRenderedPages_ManyVisitorsSearch_AndAnAbusiveOneAffectsNobodyElse()
    {
        await SeedCatalogAsync();
        await using var api = new ApiHost(database.ConnectionString);
        await using var storefront = new StorefrontHost(api);
        using var client = storefront.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

        // 6 visitors x 12 different searches: 72 pages and over 200 API reads, all cache misses.
        for (var page = 0; page < 72; page++)
        {
            using var response = await client.SendAsync(FromEdge($"/catalog?q=runner-{page}", $"203.0.113.{page % 6}"));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        Assert.True(api.StorefrontReads > 200, $"Only {api.StorefrontReads} API reads were made.");

        // One caller forges the visitor header and an extra hop on each request and never slows down.
        var refused = 0;
        for (var attempt = 0; attempt < 400; attempt++)
        {
            using var request = FromEdge("/product/runner", $"192.0.2.{attempt % 250}, 198.51.100.66");
            request.Headers.Add(StorefrontVisitorHeader.Name, $"192.0.2.{attempt % 250}");
            using var response = await client.SendAsync(request);
            if (response.StatusCode == HttpStatusCode.ServiceUnavailable) refused++;
        }

        // 300 reads are 100 product pages. Even if the loop spans two windows, half of the pages are
        // refused, while forged addresses that worked would leave none refused.
        Assert.InRange(refused, 150, 399);

        // More than 100 refused reads in the sampling window would open a shared circuit breaker.
        foreach (var path in new[] { "/", "/product/runner", "/category/shoes" })
        {
            using var response = await client.SendAsync(FromEdge(path, "203.0.113.99"));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    private static HttpRequestMessage Request(HttpMethod method, string path, string peer)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add(PeerAddressStartupFilter.HeaderName, peer);
        return request;
    }

    private static HttpRequestMessage FromStorefront(string visitor)
    {
        var request = Request(HttpMethod.Get, CatalogPath, StorefrontPeer);
        request.Headers.Add(StorefrontVisitorHeader.Name, visitor);
        return request;
    }

    private static HttpRequestMessage FromEdge(string path, string forwardedFor)
    {
        var request = Request(HttpMethod.Get, path, Gateway);
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        return request;
    }

    private static async Task<int> CountAllowedAsync(HttpClient client, int count, Func<int, HttpRequestMessage> create)
    {
        var allowed = 0;
        for (var attempt = 0; attempt < count; attempt++)
        {
            using var request = create(attempt);
            using var response = await client.SendAsync(request);
            if (response.StatusCode != HttpStatusCode.TooManyRequests)
            {
                Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.BadRequest, response.StatusCode.ToString());
                allowed++;
            }
        }

        return allowed;
    }

    private static async Task AssertTooManyRequestsAsync(HttpClient client, HttpRequestMessage request)
    {
        using (request)
        {
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
            Assert.InRange(response.Headers.RetryAfter?.Delta?.TotalSeconds ?? 0, 1, 60);
        }
    }

    private async Task SeedCatalogAsync()
    {
        var category = new Category { Id = Guid.NewGuid(), Name = "Shoes", Slug = "shoes", IsPublished = true };
        await using var db = database.CreateContext();
        db.Categories.Add(category);
        db.Products.Add(new Product
        {
            Id = Guid.NewGuid(), Name = "Runner", Slug = "runner", Description = "Runner", Price = 10m, Quantity = 5,
            CreatedOn = DateTime.UtcNow, PublishedOn = DateTime.UtcNow, IsPublished = true, CategoryId = category.Id,
        });
        await db.SaveChangesAsync();
    }

    private sealed class ApiHost(string connectionString, string? storefrontAddress = StorefrontPeer) : WebApplicationFactory<ApiProgram>
    {
        private int _storefrontReads;

        public int StorefrontReads => _storefrontReads;

        public HttpMessageHandler CreateStorefrontTransport() => new StorefrontConnection(this, Server.CreateHandler());

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            foreach (var (key, value) in new Dictionary<string, string>
            {
                ["ConnectionStrings:DefaultConnection"] = connectionString,
                ["Jwt:Key"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)),
                ["Jwt:Issuer"] = "isolated-rate-limit-tests",
                ["Jwt:Audience"] = "isolated-rate-limit-tests",
                ["ClientApp:BaseUrl"] = "https://account.example.test",
                ["EmailSettings:Enabled"] = "false",
                ["StripeCheckoutSweeper:Enabled"] = "false",
                ["Runtime:Security:EnableHsts"] = "false",
                ["Runtime:Security:EnableHttpsRedirection"] = "false",
                ["Runtime:ForwardedHeaders:Enabled"] = "true",
                ["Runtime:ForwardedHeaders:KnownProxies:0"] = Nginx,
                ["Runtime:ForwardedHeaders:KnownProxies:1"] = Gateway,
                ["Runtime:ForwardedHeaders:ForwardLimit"] = "2",
            })
            {
                builder.UseSetting(key, value);
            }

            builder.ConfigureTestServices(services =>
            {
                services.AddDataProtection().UseEphemeralDataProtectionProvider();
                services.AddSingleton<IStartupFilter, PeerAddressStartupFilter>();
                services.Replace(ServiceDescriptor.Singleton<IStorefrontHostLookup>(new FixedLookup(storefrontAddress)));
            });
        }

        private sealed class FixedLookup(string? address) : IStorefrontHostLookup
        {
            public Task<IPAddress[]> GetAddressesAsync(string hostName, CancellationToken cancellationToken)
            {
                Assert.Equal("storefront", hostName);
                return address is null
                    ? Task.FromException<IPAddress[]>(new System.Net.Sockets.SocketException(11001))
                    : Task.FromResult(new[] { IPAddress.Parse(address) });
            }
        }

        private sealed class StorefrontConnection(ApiHost api, HttpMessageHandler inner) : DelegatingHandler(inner)
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref api._storefrontReads);
                request.Headers.Remove(PeerAddressStartupFilter.HeaderName);
                request.Headers.Add(PeerAddressStartupFilter.HeaderName, StorefrontPeer);
                return base.SendAsync(request, cancellationToken);
            }
        }
    }

    private sealed class StorefrontHost(ApiHost api) : WebApplicationFactory<StorefrontProgram>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("Api:BaseUrl", "http://api:8080/api/");
            builder.UseSetting("ClientApp:BaseUrl", "https://account.example.test/");
            builder.UseSetting("PublicUrl:BaseUrl", "https://shop.example.test/");
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IStartupFilter, PeerAddressStartupFilter>();
                services.AddHttpClient<StorefrontApiClient>().ConfigurePrimaryHttpMessageHandler(api.CreateStorefrontTransport);
            });
        }
    }
}
