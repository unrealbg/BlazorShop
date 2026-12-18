namespace BlazorShop.Web.Authentication.Providers
{
    /// <summary>
    /// In-memory outcome of the last successful email-change confirmation in this app instance.
    /// The confirmation page signs the browser out, and the authentication change renders the
    /// page again without its (already scrubbed) fragment: the new instance reads the outcome
    /// here. Holds only the confirmed address, never the token; nothing is persisted.
    /// </summary>
    public sealed class EmailChangeConfirmationState
    {
        public string? ConfirmedEmail { get; private set; }

        public void SetConfirmed(string newEmail)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(newEmail);
            ConfirmedEmail = newEmail;
        }

        public void Clear() => ConfirmedEmail = null;
    }
}
