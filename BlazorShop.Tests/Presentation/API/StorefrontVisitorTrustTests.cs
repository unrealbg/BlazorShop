namespace BlazorShop.Tests.Presentation.API
{
    using System.Net;
    using System.Net.Sockets;

    using BlazorShop.API.Options;
    using BlazorShop.API.RateLimiting;
    using BlazorShop.Application.Options;

    using Microsoft.AspNetCore.Http;
    using Microsoft.Extensions.Logging.Abstractions;
    using Microsoft.Extensions.Options;
    using Microsoft.Extensions.Primitives;

    using Xunit;

    public sealed class StorefrontVisitorTrustTests
    {
        private const string Storefront = "172.30.0.5";

        [Theory]
        [InlineData(Storefront, true)]
        [InlineData("::ffff:172.30.0.5", true)]
        [InlineData("172.30.0.6", false)]
        [InlineData("172.30.0.10", false)]
        [InlineData("10.1.2.3", false)]
        [InlineData("127.0.0.1", false)]
        [InlineData("::1", false)]
        public async Task OnlyAResolvedStorefrontAddressIsTrusted(string peer, bool expected)
        {
            // The name even resolves to a proxy and to loopback; those relay external requests.
            var lookup = new FakeLookup(Storefront, "172.30.0.10", "10.1.2.3", "127.0.0.1", "::1");
            using var verifier = CreateVerifier(lookup, new ManualTime());

            Assert.Equal(expected, await verifier.IsStorefrontAsync(IPAddress.Parse(peer), default));
        }

        [Fact]
        public async Task MissingPeerOrEmptyHostName_IsNeverTrusted_AndNeedsNoLookup()
        {
            var lookup = new FakeLookup(Storefront);
            using var verifier = CreateVerifier(lookup, new ManualTime());
            using var disabled = CreateVerifier(lookup, new ManualTime(), hostName: " ");

            Assert.False(await verifier.IsStorefrontAsync(null, default));
            Assert.False(await disabled.IsStorefrontAsync(IPAddress.Parse(Storefront), default));
            Assert.Equal(0, lookup.Calls);
        }

        [Fact]
        public async Task ARecreatedStorefront_IsRecognised_AndItsOldAddressExpires()
        {
            var time = new ManualTime();
            var lookup = new FakeLookup(Storefront);
            using var verifier = CreateVerifier(lookup, time);
            Assert.True(await verifier.IsStorefrontAsync(IPAddress.Parse(Storefront), default));

            lookup.Addresses = [IPAddress.Parse("172.30.0.9")];
            Assert.True(await verifier.IsStorefrontAsync(IPAddress.Parse(Storefront), default));
            Assert.False(await verifier.IsStorefrontAsync(IPAddress.Parse("172.30.0.9"), default));
            Assert.Equal(1, lookup.Calls);

            time.Advance(TimeSpan.FromSeconds(3));
            Assert.True(await verifier.IsStorefrontAsync(IPAddress.Parse("172.30.0.9"), default));
            Assert.False(await verifier.IsStorefrontAsync(IPAddress.Parse(Storefront), default));

            lookup.Addresses = [];
            time.Advance(TimeSpan.FromSeconds(31));
            Assert.False(await verifier.IsStorefrontAsync(IPAddress.Parse("172.30.0.9"), default));
        }

        [Fact]
        public async Task FailedLookup_FailsClosed_IsNotRepeatedAtOnce_AndRecovers()
        {
            var time = new ManualTime();
            var lookup = new FakeLookup(Storefront) { Failure = new SocketException(11001) };
            using var verifier = CreateVerifier(lookup, time);

            var answers = await Task.WhenAll(Enumerable.Range(0, 20)
                .Select(_ => verifier.IsStorefrontAsync(IPAddress.Parse(Storefront), default).AsTask()));
            Assert.All(answers, Assert.False);
            Assert.Equal(1, lookup.Calls);

            lookup.Failure = null;
            time.Advance(TimeSpan.FromSeconds(3));
            Assert.True(await verifier.IsStorefrontAsync(IPAddress.Parse(Storefront), default));
        }

        [Fact]
        public async Task ALookupThatIgnoresCancellation_DoesNotHoldRequests()
        {
            using var verifier = CreateVerifier(new StalledLookup(), new ManualTime());

            var trusted = await verifier.IsStorefrontAsync(IPAddress.Parse(Storefront), default).AsTask().WaitAsync(TimeSpan.FromSeconds(10));

            Assert.False(trusted);
        }

        [Theory]
        [InlineData("GET", new[] { "203.0.113.7" }, Storefront, "203.0.113.7")]
        [InlineData("HEAD", new[] { "::ffff:203.0.113.7" }, Storefront, "203.0.113.7")]
        [InlineData("GET", new[] { "2001:db8:1:2:aaaa::7" }, Storefront, "2001:db8:1:2::")]
        [InlineData("POST", new[] { "203.0.113.7" }, Storefront, null)]
        [InlineData("GET", new[] { "203.0.113.7", "203.0.113.8" }, Storefront, null)]
        [InlineData("GET", new[] { "203.0.113.7, 203.0.113.8" }, Storefront, null)]
        [InlineData("GET", new[] { "not-an-address" }, Storefront, null)]
        [InlineData("GET", new[] { "" }, Storefront, null)]
        [InlineData("GET", new[] { "203.0.113.7" }, "172.30.0.10", null)]
        [InlineData("GET", new[] { "203.0.113.7" }, "198.51.100.1", null)]
        public async Task Middleware_AcceptsOneAddressOnAStorefrontRead_AndAlwaysRemovesTheHeader(
            string method, string[] header, string peer, string? expected)
        {
            using var verifier = CreateVerifier(new FakeLookup(Storefront), new ManualTime());
            var context = new DefaultHttpContext();
            context.Request.Method = method;
            context.Request.Headers[StorefrontVisitorHeader.Name] = new StringValues(header);
            context.Connection.RemoteIpAddress = IPAddress.Parse(peer);
            var called = false;

            await new StorefrontVisitorMiddleware(_ => { called = true; return Task.CompletedTask; }, verifier).InvokeAsync(context);

            Assert.True(called);
            Assert.False(context.Request.Headers.ContainsKey(StorefrontVisitorHeader.Name));
            Assert.Equal(expected, context.Features.Get<StorefrontVisitorFeature>()?.Address.ToString());
        }

        private static StorefrontPeerVerifier CreateVerifier(IStorefrontHostLookup lookup, TimeProvider time, string hostName = "storefront")
        {
            var options = new ApiRuntimeOptions();
            options.ForwardedHeaders.KnownProxies = ["172.30.0.10"];
            options.ForwardedHeaders.KnownNetworks = ["10.0.0.0/8"];
            options.RateLimiting.Storefront.HostName = hostName;
            return new StorefrontPeerVerifier(Options.Create(options), lookup, time, NullLogger<StorefrontPeerVerifier>.Instance);
        }

        private sealed class FakeLookup(params string[] addresses) : IStorefrontHostLookup
        {
            private int _calls;

            public int Calls => _calls;

            public IPAddress[] Addresses { get; set; } = [.. addresses.Select(IPAddress.Parse)];

            public Exception? Failure { get; set; }

            public async Task<IPAddress[]> GetAddressesAsync(string hostName, CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref _calls);
                await Task.Yield();
                return Failure is null ? Addresses : throw Failure;
            }
        }

        private sealed class StalledLookup : IStorefrontHostLookup
        {
            public Task<IPAddress[]> GetAddressesAsync(string hostName, CancellationToken cancellationToken) =>
                new TaskCompletionSource<IPAddress[]>().Task;
        }

        private sealed class ManualTime : TimeProvider
        {
            private long _ticks;

            public override long TimestampFrequency => TimeSpan.TicksPerSecond;

            public override long GetTimestamp() => _ticks;

            public void Advance(TimeSpan by) => _ticks += by.Ticks;
        }
    }
}
