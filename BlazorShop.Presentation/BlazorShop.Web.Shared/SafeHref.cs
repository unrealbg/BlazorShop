namespace BlazorShop.Web.Shared
{
    using BlazorShop.Domain.Common;

    // Use before binding a stored external URL to an href: legacy rows may hold unsafe schemes.
    public static class SafeHref
    {
        // Returns the trimmed URL when it is an absolute http(s) URL; otherwise null, so no link is rendered.
        public static string? ForExternalUrl(string? url) => SafeHttpUrl.TryNormalize(url, out var safe) ? safe : null;
    }
}
