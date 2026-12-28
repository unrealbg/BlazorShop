namespace BlazorShop.API.RateLimiting
{
    using System.Net;
    using System.Net.Sockets;

    using BlazorShop.API.Options;

    using Microsoft.Extensions.Options;

    /// <summary>Resolves the addresses of the storefront host; replaced in tests.</summary>
    public interface IStorefrontHostLookup
    {
        Task<IPAddress[]> GetAddressesAsync(string hostName, CancellationToken cancellationToken);
    }

    public sealed class DnsStorefrontHostLookup : IStorefrontHostLookup
    {
        public Task<IPAddress[]> GetAddressesAsync(string hostName, CancellationToken cancellationToken) =>
            Dns.GetHostAddressesAsync(hostName, cancellationToken);
    }

    /// <summary>
    /// Decides whether a TCP peer is the storefront, by comparing it with the addresses of the
    /// configured host name. Under Docker Compose the name is answered by the embedded DNS of the
    /// private network, so nothing in an HTTP request can influence the result. Everything fails
    /// closed: an unknown peer, a failed lookup, loopback and the configured reverse proxies (which
    /// relay external requests with their headers) are never the storefront.
    /// </summary>
    public sealed class StorefrontPeerVerifier(
        IOptions<ApiRuntimeOptions> runtimeOptions,
        IStorefrontHostLookup lookup,
        TimeProvider timeProvider,
        ILogger<StorefrontPeerVerifier> logger) : IDisposable
    {
        // A recreated storefront container can get a new address, so a match expires and a miss is retried.
        private static readonly TimeSpan MatchLifetime = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan MissRetryInterval = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan LookupTimeout = TimeSpan.FromMilliseconds(250);

        private readonly string _hostName = runtimeOptions.Value.RateLimiting.Storefront.HostName?.Trim() ?? string.Empty;
        private readonly HashSet<IPAddress> _proxies =
            [.. runtimeOptions.Value.ForwardedHeaders.KnownProxies.Select(proxy => Normalize(IPAddress.Parse(proxy)))];
        private readonly System.Net.IPNetwork[] _proxyNetworks =
            [.. runtimeOptions.Value.ForwardedHeaders.KnownNetworks.Select(network => System.Net.IPNetwork.Parse(network))];
        private readonly SemaphoreSlim _refresh = new(1, 1);
        private Snapshot? _snapshot;

        public static IPAddress Normalize(IPAddress address) =>
            address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

        public async ValueTask<bool> IsStorefrontAsync(IPAddress? peer, CancellationToken cancellationToken)
        {
            if (_hostName.Length == 0 || peer is null)
            {
                return false;
            }

            var address = Normalize(peer);
            if (IPAddress.IsLoopback(address)
                || _proxies.Contains(address)
                || _proxyNetworks.Any(network => network.Contains(address)))
            {
                return false;
            }

            if (Evaluate(address) is { } known)
            {
                return known;
            }

            await _refresh.WaitAsync(cancellationToken);
            try
            {
                if (Evaluate(address) is { } refreshed)
                {
                    return refreshed;
                }

                var addresses = await LookupAsync();
                Volatile.Write(ref _snapshot, new Snapshot(addresses, timeProvider.GetTimestamp()));
                return addresses.Contains(address);
            }
            finally
            {
                _refresh.Release();
            }
        }

        public void Dispose() => _refresh.Dispose();

        /// <summary>The cached answer, or null when the name has to be resolved again.</summary>
        private bool? Evaluate(IPAddress address)
        {
            if (Volatile.Read(ref _snapshot) is not { } snapshot)
            {
                return null;
            }

            var age = timeProvider.GetElapsedTime(snapshot.ResolvedAt);
            var matches = snapshot.Addresses.Contains(address);
            return age < (matches ? MatchLifetime : MissRetryInterval) ? matches : null;
        }

        private async Task<HashSet<IPAddress>> LookupAsync()
        {
            // Shared by every waiting request, so it does not end with the request that started it.
            using var timeout = new CancellationTokenSource(LookupTimeout);
            try
            {
                // On Linux a running system lookup ignores its token, so the wait itself is bounded too.
                var addresses = await lookup.GetAddressesAsync(_hostName, timeout.Token).WaitAsync(timeout.Token);
                return [.. addresses.Select(Normalize)];
            }
            catch (Exception exception) when (exception is SocketException or OperationCanceledException or ArgumentException)
            {
                logger.LogWarning(
                    "The storefront host {HostName} could not be resolved ({Reason}); its requests share one rate-limit bucket.",
                    _hostName,
                    exception.GetType().Name);
                return [];
            }
        }

        private sealed record Snapshot(HashSet<IPAddress> Addresses, long ResolvedAt);
    }
}
