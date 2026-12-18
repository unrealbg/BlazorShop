namespace BlazorShop.Tests.Application.Services.Authentication
{
    using BlazorShop.Application.DTOs;
    using BlazorShop.Application.DTOs.UserIdentity;
    using BlazorShop.Application.Options;
    using BlazorShop.Application.Services.Authentication;
    using BlazorShop.Application.Services.Contracts.Authentication;
    using BlazorShop.Application.Services.Contracts.Demo;
    using BlazorShop.Application.Services.Contracts.Logging;
    using BlazorShop.Application.Validations;
    using BlazorShop.Application.Validations.Authentication;
    using BlazorShop.Domain.Contracts;
    using BlazorShop.Domain.Contracts.Authentication;
    using BlazorShop.Domain.Entities.Identity;

    using Microsoft.Extensions.Options;

    using Moq;

    using Xunit;

    public sealed class EmailChangeServiceTests
    {
        private const string UserId = "user-1";
        private const string OldEmail = "old@example.com";
        private const string NewEmail = "new@example.com";

        private readonly Mock<IAppUserManager> _users = new();
        private readonly Mock<IAppTokenManager> _tokens = new(MockBehavior.Strict);
        private readonly Mock<IAccessTokenValidationCache> _cache = new();
        private readonly Mock<IEmailService> _email = new();
        private readonly Mock<IDemoRequestContext> _demo = new();
        private readonly AppUser _user = new() { Id = UserId, Email = OldEmail, UserName = OldEmail };
        private readonly EmailSettings _emailSettings = new() { Enabled = true };

        public EmailChangeServiceTests()
        {
            _users.Setup(users => users.GetUserByIdAsync(UserId)).ReturnsAsync(_user);
            _users.Setup(users => users.CanRefreshSignInAsync(_user)).ReturnsAsync(true);
            _users.Setup(users => users.CheckPasswordAsync(_user, "correct")).ReturnsAsync(true);
            _users.Setup(users => users.GenerateChangeEmailTokenAsync(_user, NewEmail)).ReturnsAsync("token+/=");
        }

        [Fact]
        public async Task Request_SendsAFragmentLinkToTheNewAddress_AndChangesNothing()
        {
            string? body = null;
            _email.Setup(email => email.SendEmailAsync(NewEmail, It.IsAny<string>(), It.IsAny<string>()))
                .Callback<string, string, string>((_, _, sent) => body = sent)
                .Returns(Task.CompletedTask);

            var result = await CreateService().RequestAsync(UserId, Request(" new@example.com "));

            Assert.Equal(EmailChangeOutcome.Requested, result.Outcome);
            Assert.Equal("Check your new email address to confirm the change.", result.Message);
            // Values are in the fragment, URL-encoded, then HTML-encoded inside the href.
            Assert.Contains("https://account.example.test/confirm-email-change#userId=user-1&amp;email=new%40example.com&amp;token=token%2B%2F%3D", body);
            Assert.DoesNotContain("?userId=", body);
            _email.Verify(email => email.SendEmailAsync(OldEmail, It.IsAny<string>(), It.IsAny<string>()), Times.Never);
            _users.Verify(users => users.ChangeEmailAndUserNameAsync(It.IsAny<AppUser>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
            _tokens.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task Request_InDemoMode_IsRefusedWithoutAnyWork()
        {
            _demo.SetupGet(demo => demo.IsDemo).Returns(true);

            var result = await CreateService().RequestAsync(UserId, Request(NewEmail));

            Assert.Equal(EmailChangeOutcome.Invalid, result.Outcome);
            Assert.Contains("demo", result.Message, StringComparison.OrdinalIgnoreCase);
            AssertNothingSent();
        }

        [Fact]
        public async Task Request_WithEmailDeliveryDisabled_IsUnavailable()
        {
            _emailSettings.Enabled = false;

            var result = await CreateService().RequestAsync(UserId, Request(NewEmail));

            Assert.Equal(EmailChangeOutcome.Unavailable, result.Outcome);
            AssertNothingSent();
        }

        [Theory]
        [InlineData("", "correct")]
        [InlineData("not-an-email", "correct")]
        [InlineData(NewEmail, "")]
        public async Task Request_WithInvalidInput_IsRefused(string newEmail, string password)
        {
            var result = await CreateService().RequestAsync(UserId, new RequestEmailChange { NewEmail = newEmail, CurrentPassword = password });

            Assert.Equal(EmailChangeOutcome.Invalid, result.Outcome);
            AssertNothingSent();
        }

        [Fact]
        public async Task Request_ForALockedOutAccount_IsRefused()
        {
            _users.Setup(users => users.CanRefreshSignInAsync(_user)).ReturnsAsync(false);

            var result = await CreateService().RequestAsync(UserId, Request(NewEmail));

            Assert.Equal(EmailChangeOutcome.Invalid, result.Outcome);
            AssertNothingSent();
        }

        [Fact]
        public async Task Request_WithTheWrongPassword_IsRefusedWithoutAToken()
        {
            var result = await CreateService().RequestAsync(UserId, Request(NewEmail, "wrong"));

            Assert.Equal(EmailChangeOutcome.Invalid, result.Outcome);
            Assert.Equal("The current password is incorrect.", result.Message);
            AssertNothingSent();
        }

        [Fact]
        public async Task Request_ForTheCurrentAddress_IsRefused()
        {
            var result = await CreateService().RequestAsync(UserId, Request("OLD@example.com"));

            Assert.Equal(EmailChangeOutcome.Invalid, result.Outcome);
            AssertNothingSent();
        }

        [Fact]
        public async Task Request_ForAnAddressInUse_IsAConflict()
        {
            _users.Setup(users => users.IsEmailInUseAsync(NewEmail, UserId)).ReturnsAsync(true);

            var result = await CreateService().RequestAsync(UserId, Request(NewEmail));

            Assert.Equal(EmailChangeOutcome.Conflict, result.Outcome);
            Assert.Equal("This email address is already in use.", result.Message);
            AssertNothingSent();
        }

        [Fact]
        public async Task Request_WhenDeliveryFails_IsUnavailable()
        {
            _email.Setup(email => email.SendEmailAsync(NewEmail, It.IsAny<string>(), It.IsAny<string>()))
                .ThrowsAsync(new InvalidOperationException("SMTP said: <token>"));

            var result = await CreateService().RequestAsync(UserId, Request(NewEmail));

            Assert.Equal(EmailChangeOutcome.Unavailable, result.Outcome);
            Assert.DoesNotContain("SMTP", result.Message);
        }

        [Fact]
        public async Task Confirm_ChangesTheEmailUnderTheAccountLock_EvictsTokens_AndNotifiesTheOldAddress()
        {
            ExecuteDelegateAndReport(PasswordChangeSessionResult.Revoked(presentedCredentialRejected: false));
            _users.Setup(users => users.ChangeEmailAndUserNameAsync(_user, NewEmail, "token")).ReturnsAsync(true);

            var result = await CreateService().ConfirmAsync(Confirm(), "203.0.113.9");

            Assert.Equal(EmailChangeOutcome.Changed, result.Outcome);
            Assert.Equal("Email changed. Sign in with your new email address.", result.Message);
            _cache.Verify(cache => cache.Evict(UserId), Times.Once);
            _email.Verify(email => email.SendEmailAsync(OldEmail, "Your sign-in email was changed", It.IsAny<string>()), Times.Once);
            _tokens.Verify(tokens => tokens.ChangeAccountAndRevokeAllSessionsAsync(UserId, It.IsAny<Func<Task<bool>>>(), "203.0.113.9", It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task Confirm_StillSucceeds_WhenTheSecurityNoticeCannotBeSent()
        {
            ExecuteDelegateAndReport(PasswordChangeSessionResult.Revoked(presentedCredentialRejected: false));
            _users.Setup(users => users.ChangeEmailAndUserNameAsync(_user, NewEmail, "token")).ReturnsAsync(true);
            _email.Setup(email => email.SendEmailAsync(OldEmail, It.IsAny<string>(), It.IsAny<string>()))
                .ThrowsAsync(new InvalidOperationException("SMTP down"));

            var result = await CreateService().ConfirmAsync(Confirm());

            Assert.Equal(EmailChangeOutcome.Changed, result.Outcome);
        }

        [Fact]
        public async Task Confirm_SkipsTheSecurityNotice_WhenEmailDeliveryIsDisabled()
        {
            _emailSettings.Enabled = false;
            ExecuteDelegateAndReport(PasswordChangeSessionResult.Revoked(presentedCredentialRejected: false));
            _users.Setup(users => users.ChangeEmailAndUserNameAsync(_user, NewEmail, "token")).ReturnsAsync(true);

            var result = await CreateService().ConfirmAsync(Confirm());

            Assert.Equal(EmailChangeOutcome.Changed, result.Outcome);
            _email.VerifyNoOtherCalls();
        }

        [Theory]
        [InlineData("missing-user")]
        [InlineData("locked-out")]
        [InlineData("same-email")]
        [InlineData("email-in-use")]
        [InlineData("token-rejected")]
        public async Task Confirm_RefusesInsideTheLock_WithTheSameGenericAnswer(string scenario)
        {
            switch (scenario)
            {
                case "missing-user":
                    _users.Setup(users => users.GetUserByIdAsync(UserId)).ReturnsAsync((AppUser?)null);
                    break;
                case "locked-out":
                    _users.Setup(users => users.CanRefreshSignInAsync(_user)).ReturnsAsync(false);
                    break;
                case "same-email":
                    _user.Email = NewEmail;
                    break;
                case "email-in-use":
                    _users.Setup(users => users.IsEmailInUseAsync(NewEmail, UserId)).ReturnsAsync(true);
                    break;
                case "token-rejected":
                    _users.Setup(users => users.ChangeEmailAndUserNameAsync(_user, NewEmail, "token")).ReturnsAsync(false);
                    break;
            }

            // The real token manager reports PasswordRejected when the delegate returns false.
            bool? delegateResult = null;
            _tokens.Setup(tokens => tokens.ChangeAccountAndRevokeAllSessionsAsync(UserId, It.IsAny<Func<Task<bool>>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .Returns(async (string _, Func<Task<bool>> change, string? _, CancellationToken _) =>
                {
                    delegateResult = await change();
                    return delegateResult.Value
                        ? PasswordChangeSessionResult.Revoked(presentedCredentialRejected: false)
                        : PasswordChangeSessionResult.PasswordRejected;
                });

            var result = await CreateService().ConfirmAsync(Confirm());

            Assert.False(delegateResult);
            Assert.Equal(EmailChangeOutcome.Invalid, result.Outcome);
            Assert.Equal(EmailChangeService.InvalidLinkMessage, result.Message);
            _cache.Verify(cache => cache.Evict(It.IsAny<string>()), Times.Never);
            _email.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task Confirm_WithAnUnknownCommitOutcome_EvictsButReportsTheGenericFailure()
        {
            _tokens.Setup(tokens => tokens.ChangeAccountAndRevokeAllSessionsAsync(UserId, It.IsAny<Func<Task<bool>>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(PasswordChangeSessionResult.Failed);

            var result = await CreateService().ConfirmAsync(Confirm());

            Assert.Equal(EmailChangeOutcome.Invalid, result.Outcome);
            Assert.Equal(EmailChangeService.InvalidLinkMessage, result.Message);
            _cache.Verify(cache => cache.Evict(UserId), Times.Once);
            _email.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task Confirm_InDemoModeOrWithAnIncompletePayload_IsRefusedWithoutTheLock()
        {
            var service = CreateService();

            var incomplete = await service.ConfirmAsync(new ConfirmEmailChange { UserId = UserId, NewEmail = NewEmail });
            _demo.SetupGet(demo => demo.IsDemo).Returns(true);
            var demo = await service.ConfirmAsync(Confirm());

            Assert.Equal(EmailChangeService.InvalidLinkMessage, incomplete.Message);
            Assert.Equal(EmailChangeService.InvalidLinkMessage, demo.Message);
            _tokens.VerifyNoOtherCalls();
        }

        private EmailChangeService CreateService() => new(
            _users.Object,
            _tokens.Object,
            _cache.Object,
            _email.Object,
            _demo.Object,
            new ValidationService(),
            new RequestEmailChangeValidator(),
            new ConfirmEmailChangeValidator(),
            Options.Create(_emailSettings),
            Options.Create(new ClientAppOptions { BaseUrl = "https://account.example.test/" }),
            Mock.Of<IAppLogger<EmailChangeService>>());

        private void ExecuteDelegateAndReport(PasswordChangeSessionResult outcome) =>
            _tokens.Setup(tokens => tokens.ChangeAccountAndRevokeAllSessionsAsync(UserId, It.IsAny<Func<Task<bool>>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .Returns(async (string _, Func<Task<bool>> change, string? _, CancellationToken _) =>
                {
                    Assert.True(await change());
                    return outcome;
                });

        private void AssertNothingSent()
        {
            _email.VerifyNoOtherCalls();
            _users.Verify(users => users.GenerateChangeEmailTokenAsync(It.IsAny<AppUser>(), It.IsAny<string>()), Times.Never);
            _tokens.VerifyNoOtherCalls();
        }

        private static RequestEmailChange Request(string newEmail, string password = "correct") =>
            new() { NewEmail = newEmail, CurrentPassword = password };

        private static ConfirmEmailChange Confirm() => new() { UserId = UserId, NewEmail = NewEmail, Token = "token" };
    }
}
