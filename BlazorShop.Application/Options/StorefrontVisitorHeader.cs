namespace BlazorShop.Application.Options
{
    /// <summary>
    /// Carries the visitor address from the server-rendered storefront to the API, so the API can
    /// rate limit each visitor instead of the storefront container. The value is only a claim: the
    /// API honours it solely on connections opened by the storefront itself.
    /// </summary>
    public static class StorefrontVisitorHeader
    {
        public const string Name = "X-BlazorShop-Storefront-Visitor";
    }
}
