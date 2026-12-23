namespace BlazorShop.Tests.Presentation.Authentication
{
    using Xunit;

    public sealed class EmailChangeMarkupTests
    {
        private const string ProfilePath = "BlazorShop.Presentation/BlazorShop.Web/Pages/Account/Profile.razor";
        private const string SettingsPath = "BlazorShop.Presentation/BlazorShop.Web/Pages/Account/Settings.razor";
        private const string ConfirmationPath = "BlazorShop.Presentation/BlazorShop.Web/Authentication/Components/EmailChangeConfirmation.razor";

        [Fact]
        public void Profile_ShowsTheSignInEmailReadOnly_AndKeepsTheEditableProfileFields()
        {
            var markup = ReadRepositoryFile(ProfilePath);

            Assert.DoesNotContain("_updateProfile.Email", markup);
            Assert.DoesNotContain("Type=\"email\"", markup);
            Assert.DoesNotContain("type=\"email\"", markup);
            Assert.Contains("data-testid=\"profile-sign-in-email\">@_userEmail</p>", markup);
            Assert.Contains("Label=\"Full Name\"", markup);
            Assert.Contains("@bind-Value=\"_updateProfile.FullName\"", markup);
            Assert.Contains("@bind-Value=\"_updateProfile.PhoneNumber\"", markup);
            Assert.Contains("\"Save changes\"", markup);
            Assert.Contains("href=\"/account/settings\"", markup);
        }

        [Fact]
        public void Settings_HasASeparateChangeEmailForm_WithAGatedSubmitAndBothFields()
        {
            var markup = ReadRepositoryFile(SettingsPath);

            Assert.Contains("<EditForm Model=\"_changePasswordModel\" OnValidSubmit=\"ChangePasswordAsync\"", markup);
            Assert.Contains("<EditForm Model=\"_emailChangeModel\" OnValidSubmit=\"RequestEmailChangeAsync\"", markup);
            Assert.Contains(">Change email</h2>", markup);
            Assert.Contains("@bind-Value=\"_emailChangeModel.NewEmail\"", markup);
            Assert.Contains("id=\"email-change-password\" type=\"password\" autocomplete=\"current-password\"", markup);
            Assert.Contains("disabled=\"@IsRequestingEmailChange\"", markup);
            Assert.Contains("AuthenticationService.RequestEmailChangeAsync(_emailChangeModel)", markup);
            Assert.Contains("_emailChangeModel.CurrentPassword = string.Empty;", markup);
            Assert.Contains("Your current email stays active until you open that link.", markup);
            Assert.DoesNotContain("MarkupString", markup);
        }

        [Fact]
        public void ConfirmationPage_UsesTheAccessLayout_NoReferrer_AndNeverRendersMarkup()
        {
            var markup = ReadRepositoryFile(ConfirmationPath);

            Assert.StartsWith("@page \"/confirm-email-change\"", markup);
            Assert.Contains("@layout AccessLayout", markup);
            Assert.Contains("<meta name=\"referrer\" content=\"no-referrer\" />", markup);
            Assert.DoesNotContain("MarkupString", markup);
            Assert.DoesNotContain("@((MarkupString", markup);
            Assert.Contains("<strong class=\"break-all\">@_newEmail</strong>", markup);
            Assert.Contains("href=\"/authentication/login/account\"", markup);
        }

        [Fact]
        public void ConfirmationPage_ReadsTheFragment_ScrubsItBeforePosting_AndClearsTheLocalSession()
        {
            var markup = ReadRepositoryFile(ConfirmationPath);

            var parse = markup.IndexOf("EmailChangeConfirmationModel.TryParseFragment(currentUri, out var link)", StringComparison.Ordinal);
            var scrub = markup.IndexOf("NavigationManager.NavigateTo(currentUri[..fragmentStart], new NavigationOptions { ReplaceHistoryEntry = true });", StringComparison.Ordinal);
            var post = markup.IndexOf("AuthenticationService.ConfirmEmailChangeAsync(link)", StringComparison.Ordinal);
            Assert.True(parse >= 0 && scrub > parse && post > scrub, "The fragment must be parsed, then scrubbed, then posted.");
            Assert.Equal(1, markup.Split("ConfirmEmailChangeAsync(").Length - 1);
            Assert.Contains("if (_started)", markup);
            Assert.DoesNotContain("ParseQueryString", markup);
            Assert.Contains("await TokenService.RemoveJwtTokenAsync(Constant.TokenStorage.Key);", markup);
            Assert.Contains("await AuthenticatedClientStateCleaner.ClearAsync();", markup);
            Assert.Contains("AuthenticationStateNotifier.NotifyAuthenticationState();", markup);
            Assert.Contains("await SessionCoordinator.RunAsync(\"logout\", async () => await AuthenticationService.Logout());", markup);
            Assert.Contains("finally", markup);
        }

        private static string ReadRepositoryFile(string relativePath)
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BlazorShop.sln")))
            {
                directory = directory.Parent;
            }

            Assert.NotNull(directory);
            return File.ReadAllText(Path.Combine(directory.FullName, relativePath));
        }
    }
}
