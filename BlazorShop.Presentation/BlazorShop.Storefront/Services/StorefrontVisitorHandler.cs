namespace BlazorShop.Storefront.Services
{
    using BlazorShop.Application.Options;

    /// <summary>
    /// Tells the API which visitor a server-side read is for, so visitors do not share the rate
    /// limit of the storefront's own address. The value is the connection address, never a header
    /// the visitor sent.
    /// </summary>
    public sealed class StorefrontVisitorHandler(IHttpContextAccessor httpContextAccessor) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Headers.Remove(StorefrontVisitorHeader.Name);
            if (httpContextAccessor.HttpContext?.Connection.RemoteIpAddress is { } visitor)
            {
                var address = visitor.IsIPv4MappedToIPv6 ? visitor.MapToIPv4() : visitor;
                request.Headers.TryAddWithoutValidation(StorefrontVisitorHeader.Name, address.ToString());
            }

            return base.SendAsync(request, cancellationToken);
        }
    }
}
