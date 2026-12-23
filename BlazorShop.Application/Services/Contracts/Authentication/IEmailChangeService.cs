namespace BlazorShop.Application.Services.Contracts.Authentication
{
    using BlazorShop.Application.DTOs.UserIdentity;

    /// <summary>
    /// Verified change of the sign-in email: a link is sent to the new address after the current
    /// password is checked, and confirming it changes the email and user name together while
    /// ending every session of the account.
    /// </summary>
    public interface IEmailChangeService
    {
        Task<EmailChangeResult> RequestAsync(string userId, RequestEmailChange request, CancellationToken cancellationToken = default);

        Task<EmailChangeResult> ConfirmAsync(ConfirmEmailChange request, string? ipAddress = null, CancellationToken cancellationToken = default);
    }
}
