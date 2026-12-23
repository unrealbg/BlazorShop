namespace BlazorShop.Web.Authentication.Providers
{
    using BlazorShop.Web.Shared.Models;

    public interface IAuthenticationSessionRefresher
    {
        Task<LoginResponse?> TryRefreshAsync(string? rejectedToken = null, bool onlyIfNeeded = false);

        /// <summary>
        /// Stores an access token the API issued with a successful credential change (for example a
        /// password change that rotated this browser's refresh cookie). Returns whether it was adopted.
        /// </summary>
        Task<bool> AdoptIssuedTokenAsync(ServiceResponse response);
    }
}