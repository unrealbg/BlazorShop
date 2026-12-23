namespace BlazorShop.Domain.Common
{
    using System.Diagnostics.CodeAnalysis;

    using BlazorShop.Domain.Constants;

    // Allowlist for externally supplied links that end up in an href (for example an order's TrackingUrl):
    // only absolute http(s) URLs with a host are accepted, so javascript:, data:, vbscript:, file: and
    // protocol-relative "//host" values are rejected.
    public static class SafeHttpUrl
    {
        public static bool IsSafe(string? value) => TryNormalize(value, out _);

        public static bool TryNormalize(string? value, [NotNullWhen(true)] out string? url)
        {
            url = null;
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            var candidate = value.Trim();
            if (candidate.Length > OrderConstraints.TrackingUrlMaxLength)
            {
                return false;
            }

            // Browsers drop tabs/newlines inside URLs ("java\tscript:") and treat '\' as '/', so neither may appear.
            foreach (var character in candidate)
            {
                if (char.IsControl(character) || char.IsWhiteSpace(character) || character == '\\')
                {
                    return false;
                }
            }

            if (!candidate.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                && !candidate.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                || string.IsNullOrEmpty(uri.Host)
                || !string.IsNullOrEmpty(uri.UserInfo))
            {
                return false;
            }

            url = candidate;
            return true;
        }
    }
}
