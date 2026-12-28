namespace BlazorShop.Web.Authentication.Components
{
    using System.Security.Claims;

    using BlazorShop.Web.Authentication.Providers;
    using BlazorShop.Web.Services;
    using BlazorShop.Web.Shared;
    using BlazorShop.Web.Shared.Models.Authentication;
    using BlazorShop.Web.Shared.Models.Notifications;

    using Microsoft.AspNetCore.Components;

    public partial class Login
    {
        private readonly AsyncActionGate _loginGate = new();
        private string _alertType = string.Empty;

        private string _message = string.Empty;

        // The form appears only once this browser is known to have no session.
        private bool _showForm;

        // The single-use ticket lives only in this component's memory: never in the URL, history
        // or browser storage. Leaving the page or "Back to sign in" discards it.
        private string? _passwordChangeTicket;

        [Parameter]
        public string Route { get; set; } = null!;

        public LoginUser User { get; set; } = new();

        public PasswordChangeModel RequiredPasswordChange { get; set; } = new();

        private bool RequiresPasswordChange => _passwordChangeTicket is not null;

        [Inject] private BlazorShop.Web.Authentication.Providers.IAuthenticationSessionCoordinator SessionCoordinator { get; set; } = default!;

        private bool IsSubmitting => _loginGate.IsRunning;

        protected override async Task OnParametersSetAsync()
        {
            var authenticationState = await this.AuthStateProvider.GetAuthenticationStateAsync();
            if (authenticationState.User.Identity?.IsAuthenticated != true)
            {
                _showForm = true;
                return;
            }

            var targetRoute = ResolveTargetRoute(authenticationState.User);
            this.NavigationManager.NavigateTo(targetRoute, replace: true);
        }

        private async Task LoginUser()
        {
            await _loginGate.RunAsync(async () =>
            {
                await ResetStatusAsync();
                var completed = await SessionCoordinator.RunAsync("login", CompleteLoginAsync);
                if (!completed) { _message = "Session coordination is unavailable. Please sign in using a browser with Web Locks support."; _alertType = "danger"; }
            });
        }

        private async Task StartDemo(string role)
        {
            await _loginGate.RunAsync(async () =>
            {
                await ResetStatusAsync();

                var completed = await SessionCoordinator.RunAsync("login", async () =>
                {
                var demoSession = await this.AuthenticationService.StartDemoSession(role);
                if (!demoSession.Success)
                {
                    _message = string.IsNullOrWhiteSpace(demoSession.Message)
                        ? "Unable to start the demo workspace."
                        : demoSession.Message;
                    _alertType = "danger";
                    return;
                }

                User.Email = demoSession.Email;
                User.Password = demoSession.Password;
                await CompleteLoginAsync();
                });
                if (!completed) { _message = "Session coordination is unavailable. Please try signing in again."; _alertType = "danger"; }
            });
        }

        private async Task CompleteLoginAsync()
        {
            var result = await this.AuthenticationService.LoginUser(this.User);

            if (!await SessionCoordinator.IsCurrentAsync()) return;

            if (!result.Success)
            {
                if (result.RequiresPasswordChange && !string.IsNullOrWhiteSpace(result.PasswordChangeTicket))
                {
                    _passwordChangeTicket = result.PasswordChangeTicket;
                    RequiredPasswordChange = new();
                    User.Password = string.Empty;
                }

                _message = string.IsNullOrWhiteSpace(result.Message) ? "Unable to sign you in right now." : result.Message;
                _alertType = "danger";
                return;
            }

            if (!await SessionCoordinator.CommitTokenAsync(result.Token)) return;
            if (!await SessionCoordinator.PublishSignedInAsync()) return;
            (this.AuthStateProvider as CustomAuthStateProvider)!.NotifyAuthenticationState();

            var authState = await this.AuthStateProvider.GetAuthenticationStateAsync();
            var targetRoute = ResolveTargetRoute(authState.User);
            var inboxLink = targetRoute.StartsWith('/') ? targetRoute : $"/{targetRoute}";
            var successMessage = string.IsNullOrWhiteSpace(result.Message) ? "You have signed in successfully." : result.Message;

            this.NotificationService.NotifySuccess(successMessage, "Signed in", NotificationKind.Authentication, link: inboxLink);
            if (await SessionCoordinator.IsCurrentAsync()) this.NavigationManager.NavigateTo(targetRoute);
        }

        private async Task CompleteRequiredPasswordChangeAsync()
        {
            await _loginGate.RunAsync(async () =>
            {
                var ticket = _passwordChangeTicket;
                if (ticket is null)
                {
                    return;
                }

                await ResetStatusAsync();
                var response = await this.AuthenticationService.CompleteRequiredPasswordChange(ticket, RequiredPasswordChange);
                if (!response.Success)
                {
                    // The ticket stays valid until it expires, so a mistyped current password can be retried.
                    _message = string.IsNullOrWhiteSpace(response.Message) ? "Unable to change your password right now." : response.Message;
                    _alertType = "danger";
                    return;
                }

                ClearRequiredPasswordChange();
                _message = string.IsNullOrWhiteSpace(response.Message)
                    ? "Password changed successfully. Please sign in with your new password."
                    : response.Message;
                _alertType = "success";
                this.NotificationService.NotifySuccess(_message, "Password updated", NotificationKind.Authentication, addToInbox: false);
            });
        }

        private void CancelRequiredPasswordChange()
        {
            ClearRequiredPasswordChange();
            _message = string.Empty;
            _alertType = string.Empty;
        }

        private void ClearRequiredPasswordChange()
        {
            _passwordChangeTicket = null;
            RequiredPasswordChange = new();
            User.Password = string.Empty;
        }

        private async Task ResetStatusAsync()
        {
            _message = string.Empty;
            _alertType = string.Empty;
            await InvokeAsync(StateHasChanged);
        }

        private string ResolveTargetRoute(ClaimsPrincipal user)
        {
            return ProtectedRouteRedirectResolver.ResolvePostLoginPath(
                this.Route,
                user.IsInRole(Constant.Administration.AdminRole));
        }
    }
}
