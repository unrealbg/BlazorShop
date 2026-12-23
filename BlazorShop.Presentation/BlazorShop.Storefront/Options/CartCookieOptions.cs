namespace BlazorShop.Storefront.Options
{
    public sealed class CartCookieOptions
    {
        public const string SectionName = "CartCookie";

        // Parent domain shared by the storefront and client app hosts. Empty keeps the cart cookie host-only.
        public string? Domain { get; set; }
    }
}
