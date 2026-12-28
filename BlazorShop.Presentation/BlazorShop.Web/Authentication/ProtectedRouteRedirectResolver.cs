namespace BlazorShop.Web.Authentication
{
    using BlazorShop.Web.Shared;

    public static class ProtectedRouteRedirectResolver
    {
        public static string? ResolveLoginRedirectPath(string? relativePath, bool isAuthenticated)
        {
            if (isAuthenticated)
            {
                return null;
            }

            var sanitizedPath = Sanitize(relativePath);

            return string.IsNullOrWhiteSpace(sanitizedPath)
                ? "/authentication/login"
                : $"/authentication/login/{sanitizedPath}";
        }

        public static string ResolvePostLoginPath(string? relativePath, bool isAdmin)
        {
            var sanitizedPath = Sanitize(relativePath);

            if (string.IsNullOrWhiteSpace(sanitizedPath)
                || !IsSafeReturnPath(sanitizedPath)
                || string.Equals(sanitizedPath, Constant.Cart.Name, StringComparison.OrdinalIgnoreCase))
            {
                return isAdmin ? "/admin" : "/account";
            }

            var normalizedPath = sanitizedPath.StartsWith("/", StringComparison.Ordinal)
                ? sanitizedPath
                : $"/{sanitizedPath}";

            if (!isAdmin && normalizedPath.StartsWith("/admin", StringComparison.OrdinalIgnoreCase))
            {
                return "/account";
            }

            return normalizedPath;
        }

        // Browsers read a backslash as a slash and drop control characters, so "\host" would leave the site.
        // The authentication pages would sign the user out again or loop back to the sign-in page.
        private static bool IsSafeReturnPath(string path)
        {
            return !path.Any(character => character == '\\' || char.IsControl(character))
                && Uri.TryCreate($"https://local.invalid/{path}", UriKind.Absolute, out var target)
                && !target.AbsolutePath.StartsWith("/authentication", StringComparison.OrdinalIgnoreCase);
        }

        private static string Sanitize(string? relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
            {
                return string.Empty;
            }

            var trimmed = relativePath.Trim().TrimStart('/');
            var queryIndex = trimmed.IndexOfAny(['?', '#']);

            return queryIndex >= 0
                ? trimmed[..queryIndex]
                : trimmed;
        }
    }
}