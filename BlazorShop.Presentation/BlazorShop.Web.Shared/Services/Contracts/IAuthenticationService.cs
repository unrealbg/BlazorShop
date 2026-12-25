namespace BlazorShop.Web.Shared.Services.Contracts
{
    using BlazorShop.Web.Shared.Models;
    using BlazorShop.Web.Shared.Models.Authentication;

    public interface IAuthenticationService
    {
        Task<ServiceResponse> CreateUser(CreateUser user);

        Task<LoginResponse> LoginUser(LoginUser user);

        Task<DemoSessionModel> StartDemoSession(string role);

        Task<QueryResult<LoginResponse>> ReviveToken();

        Task<ServiceResponse> Logout();

        Task<ServiceResponse> ChangePassword(PasswordChangeModel changePasswordDto);

        Task<ServiceResponse> CompleteRequiredPasswordChange(string ticket, PasswordChangeModel model);

        Task<ServiceResponse> ConfirmEmail(string userId, string token);

        Task<QueryResult<UserProfileModel>> GetProfile();

        Task<ServiceResponse> UpdateProfile(UpdateProfileModel model);

        /// <summary>Asks for a confirmation link to be sent to a new sign-in email (signed in).</summary>
        Task<ServiceResponse> RequestEmailChangeAsync(EmailChangeRequestModel model);

        /// <summary>Confirms a change-email link anonymously; the values travel in the POST body only.</summary>
        Task<ServiceResponse> ConfirmEmailChangeAsync(EmailChangeConfirmationModel model);
    }
}
