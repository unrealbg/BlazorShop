namespace BlazorShop.Application.Services.Authentication
{
    using System.Net;

    using BlazorShop.Application.DTOs;
    using BlazorShop.Application.DTOs.UserIdentity;
    using BlazorShop.Application.Options;
    using BlazorShop.Application.Services.Contracts.Authentication;
    using BlazorShop.Application.Services.Contracts.Demo;
    using BlazorShop.Application.Services.Contracts.Logging;
    using BlazorShop.Application.Validations;
    using BlazorShop.Domain.Contracts;
    using BlazorShop.Domain.Contracts.Authentication;
    using BlazorShop.Domain.Entities.Identity;

    using FluentValidation;

    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Options;

    public sealed class EmailChangeService : IEmailChangeService
    {
        /// <summary>Keyed sender that never logs message content (links carry a credential).</summary>
        public const string EmailServiceKey = "account-email-change";

        public const string ConfirmationPath = "confirm-email-change";

        public const string InvalidLinkMessage =
            "The email change link is invalid or has expired. Request a new email change from your account settings.";

        private readonly IAppUserManager _userManager;
        private readonly IAppTokenManager _tokenManager;
        private readonly IAccessTokenValidationCache _accessTokenValidationCache;
        private readonly IEmailService _emailService;
        private readonly IDemoRequestContext _demoRequestContext;
        private readonly IValidationService _validationService;
        private readonly IValidator<RequestEmailChange> _requestValidator;
        private readonly IValidator<ConfirmEmailChange> _confirmValidator;
        private readonly EmailSettings _emailSettings;
        private readonly ClientAppOptions _clientAppOptions;
        private readonly IAppLogger<EmailChangeService> _logger;

        public EmailChangeService(
            IAppUserManager userManager,
            IAppTokenManager tokenManager,
            IAccessTokenValidationCache accessTokenValidationCache,
            [FromKeyedServices(EmailServiceKey)] IEmailService emailService,
            IDemoRequestContext demoRequestContext,
            IValidationService validationService,
            IValidator<RequestEmailChange> requestValidator,
            IValidator<ConfirmEmailChange> confirmValidator,
            IOptions<EmailSettings> emailSettings,
            IOptions<ClientAppOptions> clientAppOptions,
            IAppLogger<EmailChangeService> logger)
        {
            _userManager = userManager;
            _tokenManager = tokenManager;
            _accessTokenValidationCache = accessTokenValidationCache;
            _emailService = emailService;
            _demoRequestContext = demoRequestContext;
            _validationService = validationService;
            _requestValidator = requestValidator;
            _confirmValidator = confirmValidator;
            _emailSettings = emailSettings.Value;
            _clientAppOptions = clientAppOptions.Value;
            _logger = logger;
        }

        public async Task<EmailChangeResult> RequestAsync(
            string userId,
            RequestEmailChange request,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);

            if (_demoRequestContext.IsDemo)
            {
                return Result(EmailChangeOutcome.Invalid, "Email changes are not available in demo sessions.");
            }

            if (!_emailSettings.Enabled)
            {
                return Result(
                    EmailChangeOutcome.Unavailable,
                    "Changing your email requires email delivery, which is currently disabled.");
            }

            var validation = await _validationService.ValidateAsync(request, _requestValidator);
            if (!validation.Success)
            {
                return Result(EmailChangeOutcome.Invalid, validation.Message ?? "The email change request is invalid.");
            }

            var user = string.IsNullOrWhiteSpace(userId) ? null : await _userManager.GetUserByIdAsync(userId);
            if (user is null || !await _userManager.CanRefreshSignInAsync(user))
            {
                return Result(EmailChangeOutcome.Invalid, "Your account cannot change its email address right now.");
            }

            // Same as a password change: a wrong password is refused without counting towards
            // lockout (the Credential rate limit bounds guessing).
            if (!await _userManager.CheckPasswordAsync(user, request.CurrentPassword))
            {
                return Result(EmailChangeOutcome.Invalid, "The current password is incorrect.");
            }

            var newEmail = request.NewEmail.Trim();
            if (string.Equals(newEmail, user.Email, StringComparison.OrdinalIgnoreCase))
            {
                return Result(EmailChangeOutcome.Invalid, "The new email address is the same as your current one.");
            }

            // Registration already tells a visitor that an address is taken; here the caller
            // is signed in, knows the password and is rate limited.
            if (await _userManager.IsEmailInUseAsync(newEmail, user.Id))
            {
                return Result(EmailChangeOutcome.Conflict, "This email address is already in use.");
            }

            var token = await _userManager.GenerateChangeEmailTokenAsync(user, newEmail);
            var link = BuildConfirmationLink(user.Id, newEmail, token);
            try
            {
                await _emailService.SendEmailAsync(
                    newEmail,
                    "Confirm your new email address",
                    $"<p>Confirm that this is the new sign-in email for your BlazorShop account by "
                    + $"<a href=\"{WebUtility.HtmlEncode(link)}\">opening this link</a>.</p>"
                    + "<p>The link expires in 2 hours. Your current email stays active until you confirm. "
                    + "If you did not ask for this change, ignore this message.</p>");
            }
            catch (Exception)
            {
                // SMTP errors can echo the message; never log it, the link or the token.
                _logger.LogError(
                    new InvalidOperationException("Email change confirmation delivery failed."),
                    $"Email change confirmation could not be delivered for user {user.Id}.");
                return Result(
                    EmailChangeOutcome.Unavailable,
                    "We couldn't send the confirmation email. Please try again later.");
            }

            _logger.LogInformation($"Email change confirmation sent for user {user.Id}.");
            return Result(EmailChangeOutcome.Requested, "Check your new email address to confirm the change.");
        }

        public async Task<EmailChangeResult> ConfirmAsync(
            ConfirmEmailChange request,
            string? ipAddress = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);

            // Every failure answers the same way: nothing reveals which check failed.
            if (_demoRequestContext.IsDemo
                || !(await _validationService.ValidateAsync(request, _confirmValidator)).Success)
            {
                return Result(EmailChangeOutcome.Invalid, InvalidLinkMessage);
            }

            var newEmail = request.NewEmail.Trim();
            string? previousEmail = null;

            // Under the account lock, in one transaction: the token check, the confirmed email,
            // the matching user name, both stamp rotations and the revocation of every refresh
            // token commit together or not at all.
            var session = await _tokenManager.ChangeAccountAndRevokeAllSessionsAsync(
                request.UserId,
                async () =>
                {
                    var user = await _userManager.GetUserByIdAsync(request.UserId);
                    if (user is null
                        || !await _userManager.CanRefreshSignInAsync(user)
                        || string.Equals(user.Email, newEmail, StringComparison.OrdinalIgnoreCase)
                        || await _userManager.IsEmailInUseAsync(newEmail, user.Id))
                    {
                        return false;
                    }

                    var current = user.Email;
                    if (!await _userManager.ChangeEmailAndUserNameAsync(user, newEmail, request.Token))
                    {
                        return false;
                    }

                    previousEmail = current;
                    return true;
                },
                ipAddress,
                cancellationToken);

            if (session.Outcome != PasswordChangeSessionOutcome.PasswordRejected)
            {
                // The stamp is (or may be) rotated: reject every older access JWT on this instance.
                _accessTokenValidationCache.Evict(request.UserId);
            }

            if (session.Outcome != PasswordChangeSessionOutcome.SessionsRevoked)
            {
                return Result(EmailChangeOutcome.Invalid, InvalidLinkMessage);
            }

            _logger.LogInformation($"Email changed for user {request.UserId}; all sessions were revoked.");
            await NotifyPreviousAddressAsync(previousEmail, request.UserId);
            return Result(EmailChangeOutcome.Changed, "Email changed. Sign in with your new email address.");
        }

        private async Task NotifyPreviousAddressAsync(string? previousEmail, string userId)
        {
            if (!_emailSettings.Enabled || string.IsNullOrWhiteSpace(previousEmail))
            {
                return;
            }

            // Best effort: the change is committed, so a delivery problem must not fail it.
            try
            {
                await _emailService.SendEmailAsync(
                    previousEmail,
                    "Your sign-in email was changed",
                    "<p>The sign-in email for your BlazorShop account was changed and every signed-in session was ended.</p>"
                    + "<p>If you did not make this change, contact support immediately.</p>");
            }
            catch (Exception)
            {
                _logger.LogWarning($"Email change security notice could not be delivered for user {userId}.");
            }
        }

        private string BuildConfirmationLink(string userId, string newEmail, string token) =>
            // The values travel in the fragment: browsers never send it to a server or in a Referer.
            $"{_clientAppOptions.BaseUrl.TrimEnd('/')}/{ConfirmationPath}"
            + $"#userId={Uri.EscapeDataString(userId)}&email={Uri.EscapeDataString(newEmail)}&token={Uri.EscapeDataString(token)}";

        private static EmailChangeResult Result(EmailChangeOutcome outcome, string message) => new(outcome, message);
    }
}
