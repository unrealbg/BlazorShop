namespace BlazorShop.Storefront.Options
{
    /// <summary>
    /// Reverse proxies whose X-Forwarded-For the storefront believes, in addition to loopback.
    /// The default is the gateway of the fixed Compose network, the address a proxy on the host
    /// connects from. Any other peer is identified by its own connection address.
    /// </summary>
    public sealed class StorefrontForwardedHeadersOptions
    {
        public const string SectionName = "ForwardedHeaders";

        public string[] KnownProxies { get; set; } = [];
    }
}
