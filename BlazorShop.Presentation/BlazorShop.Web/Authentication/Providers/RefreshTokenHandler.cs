namespace BlazorShop.Web.Authentication.Providers
{
    using System.Net;
    using System.Net.Http.Headers;
    using System.Net.Http.Json;

    using BlazorShop.Web.Shared;
    using BlazorShop.Web.Shared.Models;

    public class RefreshTokenHandler : DelegatingHandler
    {
        private static readonly HttpRequestOptionsKey<bool> RetriedKey = new("X-Refresh-Retried");

        // Credential endpoints are sent through the public client. This guard keeps a 401 from
        // them from recursively refreshing or replaying a credential if that wiring ever changes.
        private static readonly string[] NonRetryableAuthenticationRoutes =
        [
            Constant.Authentication.Login,
            Constant.Authentication.ReviveToke,
            Constant.Authentication.Logout,
            Constant.Authentication.RequiredPasswordChange,
            Constant.Authentication.ConfirmEmailChange,
        ];

        private readonly IAuthenticationSessionRefresher _sessionRefresher;

        public RefreshTokenHandler(
            IAuthenticationSessionRefresher sessionRefresher)
        {
            _sessionRefresher = sessionRefresher;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);

            if (response.StatusCode != HttpStatusCode.Unauthorized
                || (request.Options.TryGetValue(RetriedKey, out var retried) && retried)
                || IsAuthenticationRoute(request.RequestUri))
            {
                return response;
            }

            // The session is still refreshed for non-replayable requests so the next attempt
            // succeeds; only the automatic resend is limited to replayable content.
            var loginResponse = await _sessionRefresher.TryRefreshAsync(rejectedToken: request.Headers.Authorization?.Parameter);
            if (loginResponse is null || !HasReplayableContent(request.Content))
            {
                return response;
            }

            // A 401 is produced by authentication before the endpoint executes, so replaying the
            // same message once is side-effect free. Custom headers (e.g. Idempotency-Key) are kept.
            request.Options.Set(RetriedKey, true);
            request.Headers.Authorization = new AuthenticationHeaderValue(Constant.Authentication.Type, loginResponse.Token);
            response.Dispose();
            return await base.SendAsync(request, cancellationToken);
        }

        /// <summary>
        /// Only content that re-serializes identically on a second send may be replayed.
        /// Stream-backed content (multipart uploads, <see cref="StreamContent"/>) and unknown
        /// <see cref="HttpContent"/> types may already be consumed and are never retried.
        /// </summary>
        private static bool HasReplayableContent(HttpContent? content) => content switch
        {
            null => true,
            JsonContent => true,
            ByteArrayContent => true, // Includes StringContent and FormUrlEncodedContent.
            _ => false,
        };

        private static bool IsAuthenticationRoute(Uri? requestUri)
        {
            if (requestUri is null)
            {
                return false;
            }

            var path = (requestUri.IsAbsoluteUri ? requestUri.AbsolutePath : requestUri.OriginalString)
                .Split('?', 2)[0]
                .TrimEnd('/');
            return NonRetryableAuthenticationRoutes.Any(route =>
                path.EndsWith("/" + route, StringComparison.OrdinalIgnoreCase)
                || path.Equals(route, StringComparison.OrdinalIgnoreCase));
        }
    }
}
