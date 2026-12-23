namespace BlazorShop.Application.DTOs.UserIdentity
{
    /// <summary>Asks for a confirmation link to be sent to <see cref="NewEmail"/>.</summary>
    public class RequestEmailChange
    {
        public string NewEmail { get; set; } = string.Empty;

        public string CurrentPassword { get; set; } = string.Empty;
    }

    /// <summary>The values carried by the confirmation link (in its fragment, never a query string).</summary>
    public class ConfirmEmailChange
    {
        public string UserId { get; set; } = string.Empty;

        public string NewEmail { get; set; } = string.Empty;

        public string Token { get; set; } = string.Empty;
    }

    public enum EmailChangeOutcome
    {
        /// <summary>The confirmation link was sent (HTTP 202).</summary>
        Requested,

        /// <summary>The email changed and every session ended (HTTP 200).</summary>
        Changed,

        /// <summary>HTTP 400.</summary>
        Invalid,

        /// <summary>The new address belongs to another account (HTTP 409).</summary>
        Conflict,

        /// <summary>Email delivery is disabled or failed (HTTP 503).</summary>
        Unavailable,
    }

    public sealed record EmailChangeResult(EmailChangeOutcome Outcome, string Message)
    {
        public bool Success => Outcome is EmailChangeOutcome.Requested or EmailChangeOutcome.Changed;
    }
}
