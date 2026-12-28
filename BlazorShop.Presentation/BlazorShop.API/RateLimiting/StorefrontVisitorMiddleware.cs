namespace BlazorShop.API.RateLimiting
{
    using System.Net;
    using System.Net.Sockets;

    using BlazorShop.Application.Options;

    /// <summary>
    /// The storefront visitor a verified server-side rendering request was made for: an IPv4
    /// address, or the /64 network of an IPv6 one, since a single client owns that whole network.
    /// </summary>
    public sealed record StorefrontVisitorFeature(IPAddress Address)
    {
        public static StorefrontVisitorFeature Create(IPAddress visitor)
        {
            var address = StorefrontPeerVerifier.Normalize(visitor);
            if (address.AddressFamily == AddressFamily.InterNetworkV6)
            {
                var bytes = address.GetAddressBytes();
                Array.Clear(bytes, 8, 8);
                address = new IPAddress(bytes);
            }

            return new StorefrontVisitorFeature(address);
        }
    }

    /// <summary>
    /// Accepts <see cref="StorefrontVisitorHeader"/> only on a connection opened by the storefront.
    /// It must run before the forwarded-headers middleware, which replaces the connection address
    /// with one taken from a header. The header is always removed, so nothing later can trust it.
    /// </summary>
    public sealed class StorefrontVisitorMiddleware(RequestDelegate next, StorefrontPeerVerifier verifier)
    {
        public async Task InvokeAsync(HttpContext context)
        {
            if (context.Request.Headers.Remove(StorefrontVisitorHeader.Name, out var values)
                // The storefront only reads; anything else stays in the ordinary per-address bucket.
                && (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method))
                && values.Count == 1
                && IPAddress.TryParse(values[0], out var visitor)
                && await verifier.IsStorefrontAsync(context.Connection.RemoteIpAddress, context.RequestAborted))
            {
                context.Features.Set(StorefrontVisitorFeature.Create(visitor));
            }

            await next(context);
        }
    }
}
