namespace BlazorShop.Web.Shared.Models.Authentication
{
    using System.ComponentModel.DataAnnotations;

    public class EmailChangeRequestModel
    {
        [Required(ErrorMessage = "A new email address is required.")]
        [EmailAddress(ErrorMessage = "Enter a valid email address.")]
        [StringLength(256, ErrorMessage = "The email address is too long.")]
        public string NewEmail { get; set; } = string.Empty;

        [Required(ErrorMessage = "Your current password is required.")]
        public string CurrentPassword { get; set; } = string.Empty;
    }

    /// <summary>The values a change-email link carries in its URL fragment.</summary>
    public sealed class EmailChangeConfirmationModel
    {
        public string UserId { get; set; } = string.Empty;

        public string NewEmail { get; set; } = string.Empty;

        public string Token { get; set; } = string.Empty;

        /// <summary>
        /// Reads <c>#userId=..&amp;email=..&amp;token=..</c> from the fragment of <paramref name="uri"/>.
        /// Values are percent-decoded only ('+' stays '+'); a missing or empty value fails.
        /// </summary>
        public static bool TryParseFragment(string? uri, out EmailChangeConfirmationModel model)
        {
            model = new EmailChangeConfirmationModel();
            if (string.IsNullOrEmpty(uri))
            {
                return false;
            }

            var hash = uri.IndexOf('#');
            if (hash < 0 || hash == uri.Length - 1)
            {
                return false;
            }

            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in uri[(hash + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var separator = pair.IndexOf('=');
                if (separator <= 0)
                {
                    continue;
                }

                values[pair[..separator]] = Uri.UnescapeDataString(pair[(separator + 1)..]);
            }

            if (!values.TryGetValue("userId", out var userId) || string.IsNullOrWhiteSpace(userId)
                || !values.TryGetValue("email", out var email) || string.IsNullOrWhiteSpace(email)
                || !values.TryGetValue("token", out var token) || string.IsNullOrWhiteSpace(token))
            {
                return false;
            }

            model = new EmailChangeConfirmationModel { UserId = userId, NewEmail = email, Token = token };
            return true;
        }
    }
}
