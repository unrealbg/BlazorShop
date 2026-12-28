namespace BlazorShop.Application.Services.Authentication
{
    using System.Security.Claims;

    using AutoMapper;

    using BlazorShop.Application.DTOs;
    using BlazorShop.Application.DTOs.UserIdentity;
    using BlazorShop.Application.Options;
    using BlazorShop.Application.Services.Contracts.Authentication;
    using BlazorShop.Application.Services.Contracts.Logging;
    using BlazorShop.Application.Validations;
    using BlazorShop.Domain.Contracts;
    using BlazorShop.Domain.Contracts.Authentication;
    using BlazorShop.Domain.Entities.Identity;

    using FluentValidation;

    using Microsoft.Extensions.Options;

    public class AuthenticationService : IAuthenticationService
    {
        private readonly IAppTokenManager _tokenManager;
        private readonly IAppUserManager _userManager;
        private readonly IAppRoleManager _roleManager;
        private readonly IAppLogger<AuthenticationService> _logger;
        private readonly IMapper _mapper;
        private readonly IValidator<CreateUser> _createUserValidator;
        private readonly IValidator<LoginUser> _loginUserValidator;
        private readonly IValidator<ChangePassword> _changePasswordValidator;
        private readonly IValidationService _validationService;
        private readonly IEmailService _emailService;
        private readonly IRegistrationConfirmationStore _confirmationStore;
        private readonly IdentityConfirmationOptions _identityConfirmationOptions;
        private readonly IAccessTokenValidationCache _accessTokenValidationCache;
        private readonly IValidator<CompleteRequiredPasswordChange> _requiredPasswordChangeValidator;
        private readonly IPasswordChangeTicketService _passwordChangeTickets;
        private readonly IValidator<UpdateProfile> _updateProfileValidator;

        public AuthenticationService(
            IAppTokenManager tokenManager,
            IAppUserManager userManager,
            IAppRoleManager roleManager,
            IAppLogger<AuthenticationService> logger,
            IMapper mapper,
            IValidator<CreateUser> createUserValidator,
            IValidator<LoginUser> loginUserValidator,
            IValidationService validationService,
            IValidator<ChangePassword> changePasswordValidator,
            IEmailService emailService,
            IRegistrationConfirmationStore confirmationStore,
            IOptions<IdentityConfirmationOptions> identityConfirmationOptions,
            IAccessTokenValidationCache accessTokenValidationCache,
            IValidator<CompleteRequiredPasswordChange> requiredPasswordChangeValidator,
            IPasswordChangeTicketService passwordChangeTickets,
            IValidator<UpdateProfile> updateProfileValidator)
        {
            _tokenManager = tokenManager;
            _userManager = userManager;
            _roleManager = roleManager;
            _logger = logger;
            _mapper = mapper;
            _createUserValidator = createUserValidator;
            _loginUserValidator = loginUserValidator;
            _validationService = validationService;
            _changePasswordValidator = changePasswordValidator;
            _emailService = emailService;
            _confirmationStore = confirmationStore;
            _identityConfirmationOptions = identityConfirmationOptions.Value;
            _accessTokenValidationCache = accessTokenValidationCache;
            _requiredPasswordChangeValidator = requiredPasswordChangeValidator;
            _passwordChangeTickets = passwordChangeTickets;
            _updateProfileValidator = updateProfileValidator;
        }

        public async Task<ServiceResponse> CreateUser(CreateUser user)
        {
            var validationResult = await _validationService.ValidateAsync(user, _createUserValidator);

            if (!validationResult.Success)
            {
                return validationResult;
            }

            if (string.IsNullOrWhiteSpace(user.Email))
            {
                return new ServiceResponse { Message = "Email is required." };
            }

            var mappedUser = _mapper.Map<AppUser>(user);
            mappedUser.UserName = user.Email;
            mappedUser.PasswordHash = user.Password;

            if (RequiresConfirmedEmail())
            {
                var committed = await _confirmationStore.RegisterCustomerAsync(mappedUser);
                return committed switch
                {
                    RegistrationCommitResult.Created => new ServiceResponse(true, "User created successfully."),
                    RegistrationCommitResult.Duplicate => new ServiceResponse(false, "User already exists."),
                    RegistrationCommitResult.DemoNotSupported => new ServiceResponse(false, "Strict registration is unavailable in an isolated demo workspace."),
                    _ => new ServiceResponse(false, "Registration could not be confirmed. Try signing in or retrying later."),
                };
            }

            var result = await _userManager.CreateUserAsync(mappedUser);

            if (!result)
            {
                return new ServiceResponse { Message = "User already exists." };
            }

            var currentUser = await _userManager.GetUserByEmailAsync(user.Email);
            if (currentUser == null)
            {
                await RollbackCreatedUserAsync(user.Email, "Unable to remove user after create because the newly created user could not be loaded.");
                return new ServiceResponse { Message = "Unable to load the newly created user." };
            }

            bool assignedResult = await _roleManager.AddUserToRoleAsync(currentUser, "User");

            if (!assignedResult)
            {
                await RollbackCreatedUserAsync(currentUser.Email,
                    $"User with Email {currentUser.Email} failed to be removed after failed role assignment.");
                return new ServiceResponse { Message = "Error occurred in creating account." };
            }

            await TryConfirmUserForNonStrictRegistrationAsync(currentUser);

            return new ServiceResponse { Success = true, Message = "User created successfully." };
        }

        public async Task<LoginResponse> LoginUser(LoginUser user, string? ipAddress = null, string? userAgent = null)
        {
            var validationResult = await _validationService.ValidateAsync(user, _loginUserValidator);

            if (!validationResult.Success)
            {
                return new LoginResponse { Message = validationResult.Message ?? "Validation failed." };
            }

            var mappedUser = _mapper.Map<AppUser>(user);
            mappedUser.PasswordHash = user.Password;

            var currentUser = await _userManager.GetUserByEmailAsync(user.Email);
            if (currentUser == null)
            {
                return new LoginResponse { Message = "Invalid credentials." };
            }

            var loginResult = await _userManager.LoginUserAsync(mappedUser);

            if (!loginResult.Success)
            {
                if (loginResult.IsLockedOut)
                {
                    return new LoginResponse { Message = "Account is temporarily locked. Please try again later." };
                }

                if (loginResult.IsNotAllowed && RequiresConfirmedSignIn() && !currentUser.EmailConfirmed)
                {
                    return await CreateConfirmationRequiredResponseAsync(currentUser, user.Password);
                }

                return new LoginResponse { Message = "Invalid credentials." };
            }

            if (RequiresConfirmedSignIn() && !currentUser.EmailConfirmed)
            {
                return await CreateConfirmationRequiredResponseAsync(currentUser, user.Password);
            }

            if (currentUser.RequirePasswordChange)
            {
                // Reached only after the password was verified for a sign-in-eligible account, so
                // the flag is never disclosed to someone who does not know the password. No access
                // token or refresh credential is issued until the password has been changed.
                return new LoginResponse
                {
                    Message = "You must change your password before signing in.",
                    RequiresPasswordChange = true,
                    PasswordChangeTicket = _passwordChangeTickets.Issue(currentUser),
                };
            }


            var confirmedEmail = currentUser.Email;
            if (string.IsNullOrWhiteSpace(confirmedEmail))
            {
                return new LoginResponse { Message = "Email not available for user." };
            }

            var claims = await _userManager.GetUserClaimsAsync(confirmedEmail);
            if (!claims.Any(claim => claim.Type == ClaimTypes.Role))
            {
                return new LoginResponse { Message = "Invalid credentials." };
            }


            var accessToken = _tokenManager.GenerateAccessToken(claims);
            var refreshToken = _tokenManager.GetReFreshToken();

            var refreshTokenEntry = _tokenManager.CreateRefreshToken(currentUser.Id, refreshToken, ipAddress, userAgent);
            var saveTokenResult = await _tokenManager.AddRefreshTokenAsync(refreshTokenEntry);

            return saveTokenResult <= 0
                ? new LoginResponse { Message = "Error occurred in login." }
                : new LoginResponse { Success = true, Message = "Login successful.", Token = accessToken, RefreshToken = refreshToken };

        }

        public async Task<LoginResponse> ReviveToken(string refreshToken, string? ipAddress = null, string? userAgent = null,
            CancellationToken cancellationToken = default)
        {
            var rotation = await _tokenManager.RotateRefreshTokenAsync(refreshToken, ipAddress, userAgent, cancellationToken);
            return rotation is null || cancellationToken.IsCancellationRequested
                ? new LoginResponse { Message = "Invalid token." }
                : new LoginResponse { Success = true, Message = "Token revived successfully.",
                    Token = _tokenManager.GenerateAccessToken(rotation.Claims), RefreshToken = rotation.RefreshToken };
        }

        public async Task<ServiceResponse> Logout(string refreshToken, string? ipAddress = null)
        {
            if (string.IsNullOrWhiteSpace(refreshToken)) return new ServiceResponse(true, "Logged out successfully.");
            var revoked = await _tokenManager.RevokeRefreshSessionAsync(refreshToken, ipAddress);
            return revoked ? new ServiceResponse(true, "Logged out successfully.")
                : new ServiceResponse(false, "Unable to confirm logout.");
        }

        public async Task<PasswordChangeResult> ChangePassword(ChangePassword changePasswordDto, string userId, string? refreshToken = null,
            string? ipAddress = null, string? userAgent = null, CancellationToken cancellationToken = default)
        {
            var user = await _userManager.GetUserByIdAsync(userId);
            if (user == null)
            {
                return new PasswordChangeResult(false, "User not found.");
            }

            var validationResult = await this._validationService.ValidateAsync(
                                       changePasswordDto,
                                       _changePasswordValidator);
            if (!validationResult.Success)
            {
                return new PasswordChangeResult(false, validationResult.Message ?? "Validation failed.");
            }

            // The password change and the session revocation commit together: every other
            // refresh family ends, and only the caller's presented session may continue.
            var session = await _tokenManager.ChangePasswordAndRotateSessionAsync(
                userId,
                refreshToken,
                () => _userManager.ChangePasswordAsync(user, changePasswordDto.CurrentPassword, changePasswordDto.NewPassword),
                ipAddress,
                userAgent,
                cancellationToken);

            if (session.Outcome != PasswordChangeSessionOutcome.PasswordRejected)
            {
                // The rotated stamp is committed (or may be): reject every older access JWT on
                // this instance at once. The caller continues with the newly issued token.
                _accessTokenValidationCache.Evict(userId);
            }

            switch (session.Outcome)
            {
                case PasswordChangeSessionOutcome.PasswordRejected:
                    return new PasswordChangeResult(false, "Error occurred while changing password.");
                case PasswordChangeSessionOutcome.SessionRotated:
                    _logger.LogInformation($"Password changed successfully for user with ID: {userId}; other sessions were revoked.");
                    return new PasswordChangeResult(
                        true,
                        "Password changed successfully.",
                        Token: _tokenManager.GenerateAccessToken(session.Claims!),
                        RefreshToken: session.RefreshToken);
                case PasswordChangeSessionOutcome.SessionsRevoked:
                    _logger.LogInformation($"Password changed successfully for user with ID: {userId}; all sessions were revoked.");
                    return new PasswordChangeResult(
                        true,
                        "Password changed successfully.",
                        ClearRefreshCookie: session.PresentedCredentialRejected);
                default:
                    // Unknown commit outcome: return no credential and end the browser session.
                    return new PasswordChangeResult(
                        false,
                        "The password change could not be confirmed. Sign in again to continue.",
                        ClearRefreshCookie: true);
            }
        }

        public async Task<ServiceResponse> CompleteRequiredPasswordChange(CompleteRequiredPasswordChange request, string? ipAddress = null,
            CancellationToken cancellationToken = default)
        {
            // One response for every ticket, account or password failure: nothing reveals which check failed.
            const string failureMessage = "The password could not be changed. Sign in again to restart the password change.";
            var validationResult = await _validationService.ValidateAsync(request, _requiredPasswordChangeValidator);
            if (!validationResult.Success)
            {
                return validationResult;
            }

            var ticket = _passwordChangeTickets.Read(request.Ticket);
            if (ticket is null)
            {
                return new ServiceResponse(false, failureMessage);
            }

            // Runs under the account lock in one transaction: the password, the rotated stamp
            // (which makes the ticket single-use), the cleared flag and the revocation of every
            // refresh token commit together. Nothing is issued; the user signs in normally after.
            var session = await _tokenManager.ChangePasswordAndRotateSessionAsync(
                ticket.UserId,
                presentedRefreshToken: null,
                async () =>
                {
                    var user = await _userManager.GetUserByIdAsync(ticket.UserId);
                    if (user is null
                        || !user.RequirePasswordChange
                        || !_passwordChangeTickets.IsBoundTo(ticket, user)
                        || !await _userManager.CanRefreshSignInAsync(user))
                    {
                        return false;
                    }

                    // Persisted by the password update below, in the same transaction.
                    user.RequirePasswordChange = false;
                    var changed = await _userManager.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
                    if (!changed)
                    {
                        user.RequirePasswordChange = true;
                    }

                    return changed;
                },
                ipAddress,
                userAgent: null,
                cancellationToken);

            if (session.Outcome == PasswordChangeSessionOutcome.PasswordRejected)
            {
                return new ServiceResponse(false, failureMessage);
            }

            // The stamp is (or may be) rotated: reject older access JWTs on this instance at once.
            _accessTokenValidationCache.Evict(ticket.UserId);
            if (session.Outcome != PasswordChangeSessionOutcome.SessionsRevoked)
            {
                return new ServiceResponse(false, failureMessage);
            }

            _logger.LogInformation($"Required password change completed for user with ID: {ticket.UserId}; all sessions were revoked.");
            return new ServiceResponse(true, "Password changed successfully. Please sign in with your new password.");
        }

        public async Task<bool> CheckPasswordAsync(AppUser user, string password)
        {
            return await _userManager.CheckPasswordAsync(user, password);
        }

        public async Task<ServiceResponse> ConfirmEmail(string userId, string token)
        {
            var user = await _userManager.GetUserByIdAsync(userId);
            if (user == null)
            {
                return new ServiceResponse { Message = "Invalid user ID." };
            }

            var result = await _userManager.ConfirmEmailAsync(user, token);
            if (!result)
            {
                return new ServiceResponse { Message = "Email confirmation failed." };
            }

            return new ServiceResponse { Success = true, Message = "Email confirmed successfully." };
        }

        public async Task SendConfirmationEmail(string email, string confirmationLink)
        {
            await _emailService.SendEmailAsync(email, "Confirm your email", confirmationLink);
        }

        public async Task<UserProfile?> GetProfile(string userId)
        {
            var user = string.IsNullOrWhiteSpace(userId) ? null : await _userManager.GetUserByIdAsync(userId);
            return user is null
                ? null
                : new UserProfile
                {
                    FullName = user.FullName,
                    Email = user.Email,
                    PhoneNumber = user.PhoneNumber,
                    DefaultShippingAddress = new DefaultShippingAddress
                    {
                        AddressLine1 = user.ShippingAddressLine1,
                        AddressLine2 = user.ShippingAddressLine2,
                        City = user.ShippingCity,
                        PostalCode = user.ShippingPostalCode,
                        Country = user.ShippingCountry,
                    },
                };
        }

        public async Task<ServiceResponse> UpdateProfile(string userId, UpdateProfile dto)
        {
            if (string.IsNullOrWhiteSpace(userId))
            {
                return new ServiceResponse(false, "Invalid user id.");
            }

            if (string.IsNullOrWhiteSpace(dto.FullName))
            {
                return new ServiceResponse(false, "Full name is required.");
            }

            var validation = await _validationService.ValidateAsync(dto, _updateProfileValidator);
            if (!validation.Success)
            {
                return validation;
            }

            var user = await _userManager.GetUserByIdAsync(userId);
            if (user is null)
            {
                return new ServiceResponse(false, "Failed to update profile.");
            }

            // The sign-in email changes only through the verified change-email flow.
            if (!string.IsNullOrWhiteSpace(dto.Email)
                && !string.Equals(dto.Email.Trim(), user.Email, StringComparison.OrdinalIgnoreCase))
            {
                return new ServiceResponse(false, "Use Change email to change your email address.");
            }

            var ok = await _userManager.UpdateUserAsync(
                userId,
                dto.FullName,
                dto.PhoneNumber,
                dto.DefaultShippingAddress?.Normalize());
            return ok
                ? new ServiceResponse(true, "Profile updated successfully.")
                : new ServiceResponse(false, "Failed to update profile.");
        }

        private bool RequiresConfirmedSignIn()
        {
            return _identityConfirmationOptions.RequireConfirmedAccount || _identityConfirmationOptions.RequireConfirmedEmail;
        }

        private bool RequiresConfirmedEmail()
        {
            return _identityConfirmationOptions.RequireConfirmedEmail;
        }

        private async Task<LoginResponse> CreateConfirmationRequiredResponseAsync(AppUser currentUser, string password)
        {
            await _confirmationStore.RequestDeliveryAsync(currentUser.Id, password);
            _logger.LogWarning($"Unconfirmed sign-in was refused for account {currentUser.Id}.");

            return new LoginResponse
                       {
                           Success = false,
                           // Same public response for eligibility, coalescing, rate limiting
                           // and storage failure; do not expose a password/resend oracle.
                           Message = "Email not confirmed. If eligible, confirmation delivery has been queued; requests are subject to delivery limits."
                       };
        }

        private async Task TryConfirmUserForNonStrictRegistrationAsync(AppUser currentUser)
        {
            if (currentUser.EmailConfirmed)
            {
                return;
            }

            try
            {
                var token = await _userManager.GenerateEmailConfirmationTokenAsync(currentUser);
                var confirmationResult = await _userManager.ConfirmEmailAsync(currentUser, token);
                if (!confirmationResult)
                {
                    _logger.LogWarning($"User was created without confirmation requirements, but local email confirmation could not be completed. Email: {currentUser.Email}, UserId: {currentUser.Id}");
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Failed to locally confirm email for user created without confirmation requirements. Email: {currentUser.Email}, UserId: {currentUser.Id}");
            }
        }

        private async Task RollbackCreatedUserAsync(string? email, string rollbackFailureMessage)
        {
            if (string.IsNullOrWhiteSpace(email))
            {
                _logger.LogError(
                    new InvalidOperationException("Cannot remove user because email is missing."),
                    "Cannot remove user because email is missing.");
                return;
            }

            var removeUserResult = await _userManager.RemoveUserByEmail(email);
            if (removeUserResult <= 0)
            {
                _logger.LogError(new Exception(rollbackFailureMessage), rollbackFailureMessage);
            }
        }
    }
}
