namespace BlazorShop.Tests.Application.Services.Authentication
{
    using System.Security.Claims;

    using AutoMapper;

    using BlazorShop.Application.DTOs;
    using BlazorShop.Application.DTOs.UserIdentity;
    using BlazorShop.Application.Options;
    using BlazorShop.Application.Services.Authentication;
    using BlazorShop.Application.Services.Contracts.Authentication;
    using BlazorShop.Application.Services.Contracts.Logging;
    using BlazorShop.Application.Validations;
    using BlazorShop.Application.Validations.Authentication;
    using BlazorShop.Domain.Constants;
    using BlazorShop.Domain.Contracts;
    using BlazorShop.Domain.Contracts.Authentication;
    using BlazorShop.Domain.Entities.Identity;

    using FluentValidation;

    using Microsoft.Extensions.Options;

    using Moq;

    using Xunit;

    public class AuthenticationServiceTests
    {
        private readonly Mock<IAppTokenManager> _tokenManagerMock;
        private readonly Mock<IAppUserManager> _userManagerMock;
        private readonly Mock<IAppRoleManager> _roleManagerMock;
        private readonly Mock<IAppLogger<AuthenticationService>> _loggerMock;
        private readonly Mock<IMapper> _mapperMock;
        private readonly Mock<IValidator<CreateUser>> _createUserValidatorMock;
        private readonly Mock<IValidator<LoginUser>> _loginUserValidatorMock;
        private readonly Mock<IValidator<ChangePassword>> _changePasswordValidatorMock;
        private readonly Mock<IValidationService> _validationServiceMock;
        private readonly AuthenticationService _authenticationService;
        private readonly Mock<IEmailService> _emailServiceMock;
        private readonly Mock<IRegistrationConfirmationStore> _confirmationStoreMock = new();
        private readonly Mock<IAccessTokenValidationCache> _accessTokenValidationCacheMock = new();
        private readonly Mock<IValidator<CompleteRequiredPasswordChange>> _requiredPasswordChangeValidatorMock = new();
        private readonly Mock<IPasswordChangeTicketService> _passwordChangeTicketsMock = new();

        public AuthenticationServiceTests()
        {
            _tokenManagerMock = new Mock<IAppTokenManager>();
            _userManagerMock = new Mock<IAppUserManager>();
            _roleManagerMock = new Mock<IAppRoleManager>();
            _loggerMock = new Mock<IAppLogger<AuthenticationService>>();
            _mapperMock = new Mock<IMapper>();
            _createUserValidatorMock = new Mock<IValidator<CreateUser>>();
            _loginUserValidatorMock = new Mock<IValidator<LoginUser>>();
            _changePasswordValidatorMock = new Mock<IValidator<ChangePassword>>();
            _validationServiceMock = new Mock<IValidationService>();
            _emailServiceMock = new Mock<IEmailService>();
            _confirmationStoreMock.Setup(store => store.RegisterCustomerAsync(It.IsAny<AppUser>())).ReturnsAsync(RegistrationCommitResult.Created);
            _confirmationStoreMock.Setup(store => store.RequestDeliveryAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync(ConfirmationRequestResult.Queued);

            _validationServiceMock.Setup(service => service.ValidateAsync(It.IsAny<UpdateProfile>(), It.IsAny<IValidator<UpdateProfile>>()))
                .Returns((UpdateProfile profile, IValidator<UpdateProfile> validator) => new ValidationService().ValidateAsync(profile, validator));

            _authenticationService = CreateAuthenticationService();
        }

        private AuthenticationService CreateAuthenticationService(IdentityConfirmationOptions? identityConfirmationOptions = null)
        {
            return new AuthenticationService(
                _tokenManagerMock.Object,
                _userManagerMock.Object,
                _roleManagerMock.Object,
                _loggerMock.Object,
                _mapperMock.Object,
                _createUserValidatorMock.Object,
                _loginUserValidatorMock.Object,
                _validationServiceMock.Object,
                _changePasswordValidatorMock.Object,
                _emailServiceMock.Object,
                _confirmationStoreMock.Object,
                Options.Create(identityConfirmationOptions ?? new IdentityConfirmationOptions()),
                _accessTokenValidationCacheMock.Object,
                _requiredPasswordChangeValidatorMock.Object,
                _passwordChangeTicketsMock.Object,
                new UpdateProfileValidator());
        }

        [Fact]
        public async Task LoginUser_WhenPasswordChangeIsRequired_ReturnsTicketAndIssuesNoCredential()
        {
            var loginUser = new LoginUser { Email = "test@example.com", Password = "Password123" };
            var appUser = new AppUser { Id = "userId", Email = loginUser.Email, EmailConfirmed = true, RequirePasswordChange = true };
            _validationServiceMock.Setup(v => v.ValidateAsync(loginUser, _loginUserValidatorMock.Object)).ReturnsAsync(new ServiceResponse { Success = true });
            _mapperMock.Setup(m => m.Map<AppUser>(loginUser)).Returns(new AppUser { Email = loginUser.Email });
            _userManagerMock.Setup(u => u.GetUserByEmailAsync(loginUser.Email)).ReturnsAsync(appUser);
            _userManagerMock.Setup(u => u.LoginUserAsync(It.IsAny<AppUser>())).ReturnsAsync(new UserLoginResult(true));
            _passwordChangeTicketsMock.Setup(t => t.Issue(appUser)).Returns("issued-ticket");

            var result = await _authenticationService.LoginUser(loginUser);

            Assert.False(result.Success);
            Assert.True(result.RequiresPasswordChange);
            Assert.Equal("issued-ticket", result.PasswordChangeTicket);
            Assert.True(string.IsNullOrEmpty(result.Token));
            Assert.True(string.IsNullOrEmpty(result.RefreshToken));
            _userManagerMock.Verify(u => u.GetUserClaimsAsync(It.IsAny<string>()), Times.Never);
            _tokenManagerMock.Verify(t => t.GenerateAccessToken(It.IsAny<List<Claim>>()), Times.Never);
            _tokenManagerMock.Verify(t => t.AddRefreshTokenAsync(It.IsAny<RefreshToken>()), Times.Never);
        }

        [Theory]
        [InlineData("wrong-password")]
        [InlineData("locked-out")]
        public async Task LoginUser_WhenPasswordOrEligibilityFails_DoesNotDiscloseTheRequiredChange(string scenario)
        {
            var loginUser = new LoginUser { Email = "test@example.com", Password = "Password123" };
            var appUser = new AppUser { Id = "userId", Email = loginUser.Email, EmailConfirmed = true, RequirePasswordChange = true };
            _validationServiceMock.Setup(v => v.ValidateAsync(loginUser, _loginUserValidatorMock.Object)).ReturnsAsync(new ServiceResponse { Success = true });
            _mapperMock.Setup(m => m.Map<AppUser>(loginUser)).Returns(new AppUser { Email = loginUser.Email });
            _userManagerMock.Setup(u => u.GetUserByEmailAsync(loginUser.Email)).ReturnsAsync(appUser);
            _userManagerMock.Setup(u => u.LoginUserAsync(It.IsAny<AppUser>()))
                .ReturnsAsync(new UserLoginResult(false, IsLockedOut: scenario == "locked-out"));

            var result = await _authenticationService.LoginUser(loginUser);

            Assert.False(result.Success);
            Assert.False(result.RequiresPasswordChange);
            Assert.Null(result.PasswordChangeTicket);
            _passwordChangeTicketsMock.Verify(t => t.Issue(It.IsAny<AppUser>()), Times.Never);
        }

        [Fact]
        public async Task CompleteRequiredPasswordChange_WithUnreadableTicket_FailsWithoutTouchingTheAccount()
        {
            var request = RequiredChangeRequest();
            _validationServiceMock.Setup(v => v.ValidateAsync(request, _requiredPasswordChangeValidatorMock.Object)).ReturnsAsync(new ServiceResponse { Success = true });
            _passwordChangeTicketsMock.Setup(t => t.Read(request.Ticket)).Returns((PasswordChangeTicket?)null);

            var result = await _authenticationService.CompleteRequiredPasswordChange(request);

            Assert.False(result.Success);
            _tokenManagerMock.Verify(t => t.ChangePasswordAndRotateSessionAsync(It.IsAny<string>(), It.IsAny<string?>(),
                It.IsAny<Func<Task<bool>>>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
            _accessTokenValidationCacheMock.Verify(cache => cache.Evict(It.IsAny<string>(), It.IsAny<string?>()), Times.Never);
        }

        [Fact]
        public async Task CompleteRequiredPasswordChange_ClearsFlagWithThePasswordUpdate_AndEvictsValidationCache()
        {
            var request = RequiredChangeRequest();
            var ticket = new PasswordChangeTicket("userId", "stamp-hash", string.Empty);
            var user = new AppUser { Id = "userId", Email = "test@example.com", RequirePasswordChange = true };
            bool? flagWhenPasswordWasSaved = null;
            SetupRequiredChange(request, ticket, user);
            _userManagerMock.Setup(u => u.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword))
                .Callback(() => flagWhenPasswordWasSaved = user.RequirePasswordChange)
                .ReturnsAsync(true);

            var result = await _authenticationService.CompleteRequiredPasswordChange(request, "203.0.113.5");

            Assert.True(result.Success, result.Message);
            Assert.False(flagWhenPasswordWasSaved);
            Assert.False(user.RequirePasswordChange);
            _accessTokenValidationCacheMock.Verify(cache => cache.Evict("userId", null), Times.Once);
        }

        [Theory]
        [InlineData("flag-already-cleared")]
        [InlineData("stamp-changed")]
        [InlineData("not-eligible")]
        [InlineData("wrong-current-password")]
        public async Task CompleteRequiredPasswordChange_StaleTicketOrWrongPassword_ChangesNothing(string scenario)
        {
            var request = RequiredChangeRequest();
            var ticket = new PasswordChangeTicket("userId", "stamp-hash", string.Empty);
            var user = new AppUser { Id = "userId", Email = "test@example.com", RequirePasswordChange = scenario != "flag-already-cleared" };
            SetupRequiredChange(request, ticket, user, boundToStamp: scenario != "stamp-changed", eligible: scenario != "not-eligible");
            _userManagerMock.Setup(u => u.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword)).ReturnsAsync(false);

            var result = await _authenticationService.CompleteRequiredPasswordChange(request);

            Assert.False(result.Success);
            Assert.Equal(scenario != "flag-already-cleared", user.RequirePasswordChange);
            _accessTokenValidationCacheMock.Verify(cache => cache.Evict(It.IsAny<string>(), It.IsAny<string?>()), Times.Never);
            if (scenario != "wrong-current-password")
            {
                _userManagerMock.Verify(u => u.ChangePasswordAsync(It.IsAny<AppUser>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
            }
        }

        private static CompleteRequiredPasswordChange RequiredChangeRequest() => new()
        {
            Ticket = "ticket",
            CurrentPassword = "OldPassword123!",
            NewPassword = "NewPassword123!",
            ConfirmPassword = "NewPassword123!",
        };

        private void SetupRequiredChange(CompleteRequiredPasswordChange request, PasswordChangeTicket ticket, AppUser user,
            bool boundToStamp = true, bool eligible = true)
        {
            _validationServiceMock.Setup(v => v.ValidateAsync(request, _requiredPasswordChangeValidatorMock.Object)).ReturnsAsync(new ServiceResponse { Success = true });
            _passwordChangeTicketsMock.Setup(t => t.Read(request.Ticket)).Returns(ticket);
            _passwordChangeTicketsMock.Setup(t => t.IsBoundTo(ticket, user)).Returns(boundToStamp);
            _userManagerMock.Setup(u => u.GetUserByIdAsync(ticket.UserId)).ReturnsAsync(user);
            _userManagerMock.Setup(u => u.CanRefreshSignInAsync(user)).ReturnsAsync(eligible);
            // Mirrors the real contract: the callback runs under the account lock; a rejected
            // change commits nothing, and a completed one revokes every refresh token.
            _tokenManagerMock
                .Setup(manager => manager.ChangePasswordAndRotateSessionAsync(ticket.UserId, null,
                    It.IsAny<Func<Task<bool>>>(), It.IsAny<string?>(), null, It.IsAny<CancellationToken>()))
                .Returns(async (string _, string? _, Func<Task<bool>> changePassword, string? _, string? _, CancellationToken _) =>
                    await changePassword() ? PasswordChangeSessionResult.Revoked(false) : PasswordChangeSessionResult.PasswordRejected);
        }

        [Fact]
        public async Task CreateUser_StrictRegistrationUsesAtomicCustomerAndIntentPortWithoutSmtp()
        {
            // Arrange
            var createUser = new CreateUser { Email = "test@example.com", Password = "Password123", ConfirmPassword = "Password123", FullName = "Test User" };
            var mappedUser = new AppUser { Id = "user-id", Email = createUser.Email, PasswordHash = createUser.Password, EmailConfirmed = false };

            _validationServiceMock.Setup(v => v.ValidateAsync(createUser, _createUserValidatorMock.Object))
                .ReturnsAsync(new ServiceResponse { Success = true });
            _mapperMock.Setup(m => m.Map<AppUser>(createUser)).Returns(mappedUser);
            _userManagerMock.Setup(u => u.CreateUserAsync(mappedUser)).ReturnsAsync(true);
            _userManagerMock.Setup(u => u.GetUserByEmailAsync(createUser.Email))
                .ReturnsAsync(mappedUser);
            _roleManagerMock.Setup(r => r.AddUserToRoleAsync(mappedUser, "User"))
                .ReturnsAsync(true);
            _userManagerMock.Setup(u => u.GenerateEmailConfirmationTokenAsync(mappedUser))
                .ReturnsAsync("confirmation-token");

            // Act
            var result = await _authenticationService.CreateUser(createUser);

            // Assert
            Assert.True(result.Success);
            Assert.Equal("User created successfully.", result.Message);
            _confirmationStoreMock.Verify(store => store.RegisterCustomerAsync(mappedUser), Times.Once);
            _roleManagerMock.Verify(r => r.AddUserToRoleAsync(mappedUser, "User"), Times.Never);
            _roleManagerMock.Verify(r => r.AddUserToRoleAsync(mappedUser, "Admin"), Times.Never);
            _userManagerMock.Verify(u => u.GetAllUsersAsync(), Times.Never);
            _emailServiceMock.Verify(e => e.SendEmailAsync(createUser.Email, "Confirm your email", It.IsAny<string>()), Times.Never);
            _userManagerMock.Verify(u => u.ConfirmEmailAsync(It.IsAny<AppUser>(), It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task CreateUser_ShouldReturnValidationError_WhenValidationFails()
        {
            // Arrange
            var createUser = new CreateUser { Email = "invalid@example.com", Password = "123", ConfirmPassword = "123", FullName = "Invalid User" };

            _validationServiceMock
                .Setup(v => v.ValidateAsync(createUser, _createUserValidatorMock.Object))
                .ReturnsAsync(new ServiceResponse { Success = false, Message = "Validation failed" });

            // Act
            var result = await _authenticationService.CreateUser(createUser);

            // Assert
            Assert.False(result.Success);
            Assert.Equal("Validation failed", result.Message);
        }

        [Fact]
        public async Task CreateUser_ShouldReturnError_WhenUserAlreadyExists()
        {
            // Arrange
            var createUser = new CreateUser { Email = "test@example.com", Password = "Password123", ConfirmPassword = "Password123", FullName = "Test User" };
            var mappedUser = new AppUser { Email = createUser.Email, PasswordHash = createUser.Password };

            _validationServiceMock
                .Setup(v => v.ValidateAsync(createUser, _createUserValidatorMock.Object))
                .ReturnsAsync(new ServiceResponse { Success = true });
            _mapperMock.Setup(m => m.Map<AppUser>(createUser)).Returns(mappedUser);
            _userManagerMock.Setup(u => u.CreateUserAsync(mappedUser)).ReturnsAsync(false);
            _confirmationStoreMock.Setup(store => store.RegisterCustomerAsync(mappedUser)).ReturnsAsync(RegistrationCommitResult.Duplicate);

            // Act
            var result = await _authenticationService.CreateUser(createUser);

            // Assert
            Assert.False(result.Success);
            Assert.Equal("User already exists.", result.Message);
        }

        [Fact]
        public async Task CreateUser_UnconfirmedCommitDoesNotDeleteUserOrAttemptSmtp()
        {
            // Arrange
            var createUser = new CreateUser { Email = "test@example.com", Password = "Password123", ConfirmPassword = "Password123", FullName = "Test User" };
            var mappedUser = new AppUser { Id = "user-id", Email = createUser.Email, PasswordHash = createUser.Password, EmailConfirmed = false };

            _validationServiceMock
                .Setup(v => v.ValidateAsync(createUser, _createUserValidatorMock.Object))
                .ReturnsAsync(new ServiceResponse { Success = true });
            _mapperMock.Setup(m => m.Map<AppUser>(createUser)).Returns(mappedUser);
            _userManagerMock.Setup(u => u.CreateUserAsync(mappedUser)).ReturnsAsync(true);
            _userManagerMock.Setup(u => u.GetUserByEmailAsync(createUser.Email)).ReturnsAsync(mappedUser);
            _roleManagerMock.Setup(r => r.AddUserToRoleAsync(mappedUser, "User")).ReturnsAsync(true);
            _userManagerMock.Setup(u => u.GenerateEmailConfirmationTokenAsync(mappedUser)).ReturnsAsync("confirmation-token");
            _emailServiceMock.Setup(e => e.SendEmailAsync(createUser.Email, It.IsAny<string>(), It.IsAny<string>()))
                .ThrowsAsync(new Exception("Email service error"));
            _userManagerMock.Setup(u => u.RemoveUserByEmail(createUser.Email)).ReturnsAsync(1);
            _confirmationStoreMock.Setup(store => store.RegisterCustomerAsync(mappedUser)).ReturnsAsync(RegistrationCommitResult.Unavailable);

            // Act
            var result = await _authenticationService.CreateUser(createUser);

            // Assert
            Assert.False(result.Success);
            Assert.Equal("Registration could not be confirmed. Try signing in or retrying later.", result.Message);
            _userManagerMock.Verify(u => u.RemoveUserByEmail(It.IsAny<string>()), Times.Never);
            _emailServiceMock.Verify(e => e.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task CreateUser_ShouldReturnError_WhenRoleAssignmentFails()
        {
            var nonStrict = CreateAuthenticationService(new IdentityConfirmationOptions { RequireConfirmedAccount = false, RequireConfirmedEmail = false });
            // Arrange
            var createUser = new CreateUser { Email = "test@example.com", Password = "Password123", ConfirmPassword = "Password123", FullName = "Test User" };
            var mappedUser = new AppUser { Email = createUser.Email, PasswordHash = createUser.Password };

            _validationServiceMock
                .Setup(v => v.ValidateAsync(createUser, _createUserValidatorMock.Object))
                .ReturnsAsync(new ServiceResponse { Success = true });
            _mapperMock.Setup(m => m.Map<AppUser>(createUser)).Returns(mappedUser);
            _userManagerMock.Setup(u => u.CreateUserAsync(mappedUser)).ReturnsAsync(true);
            _userManagerMock.Setup(u => u.GetUserByEmailAsync(createUser.Email)).ReturnsAsync(mappedUser);
            _roleManagerMock.Setup(r => r.AddUserToRoleAsync(mappedUser, "User")).ReturnsAsync(false);
            _userManagerMock.Setup(u => u.RemoveUserByEmail(createUser.Email)).ReturnsAsync(0);

            // Act
            var result = await nonStrict.CreateUser(createUser);

            // Assert
            Assert.False(result.Success);
            Assert.Equal("Error occurred in creating account.", result.Message);
            _loggerMock.Verify(l => l.LogError(It.IsAny<Exception>(), It.IsAny<string>()), Times.Once);
        }

        [Fact]
        public async Task CreateUser_ReturnsValidationError_WhenValidationFails()
        {
            // Arrange
            var createUser = new CreateUser { Email = "invalid@example.com", Password = "123", ConfirmPassword = "123", FullName = "Invalid User" };

            _validationServiceMock
                .Setup(v => v.ValidateAsync(createUser, _createUserValidatorMock.Object))
                .ReturnsAsync(new ServiceResponse { Success = false, Message = "Validation failed" });

            // Act
            var result = await _authenticationService.CreateUser(createUser);

            // Assert
            Assert.NotNull(result);
            Assert.False(result.Success);
            Assert.Equal("Validation failed", result.Message);
        }

        [Fact]
        public async Task CreateUser_ReturnsSuccess_WhenConfirmationIsNotRequired()
        {
            // Arrange
            var authenticationService = CreateAuthenticationService(new IdentityConfirmationOptions
            {
                RequireConfirmedAccount = false,
                RequireConfirmedEmail = false,
            });

            var createUser = new CreateUser { Email = "test@example.com", Password = "Password123", ConfirmPassword = "Password123", FullName = "Test User" };
            var mappedUser = new AppUser { Id = "user-id", Email = createUser.Email, PasswordHash = createUser.Password, EmailConfirmed = false };

            _validationServiceMock
                .Setup(v => v.ValidateAsync(createUser, _createUserValidatorMock.Object))
                .ReturnsAsync(new ServiceResponse { Success = true });
            _mapperMock.Setup(m => m.Map<AppUser>(createUser)).Returns(mappedUser);
            _userManagerMock.Setup(u => u.CreateUserAsync(mappedUser)).ReturnsAsync(true);
            _userManagerMock.Setup(u => u.GetUserByEmailAsync(createUser.Email)).ReturnsAsync(mappedUser);
            _roleManagerMock.Setup(r => r.AddUserToRoleAsync(mappedUser, "User")).ReturnsAsync(true);
            _userManagerMock.Setup(u => u.GenerateEmailConfirmationTokenAsync(mappedUser)).ReturnsAsync("confirmation-token");
            _userManagerMock.Setup(u => u.ConfirmEmailAsync(mappedUser, "confirmation-token")).ReturnsAsync(true);

            // Act
            var result = await authenticationService.CreateUser(createUser);

            // Assert
            Assert.NotNull(result);
            Assert.True(result.Success);
            Assert.Equal("User created successfully.", result.Message);
            _emailServiceMock.Verify(e => e.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
            _userManagerMock.Verify(u => u.ConfirmEmailAsync(mappedUser, "confirmation-token"), Times.Once);
        }

        [Fact]
        public async Task CreateUser_ReturnsSuccess_WhenConfirmationIsNotRequiredAndMailSenderFails()
        {
            // Arrange
            var authenticationService = CreateAuthenticationService(new IdentityConfirmationOptions
            {
                RequireConfirmedAccount = false,
                RequireConfirmedEmail = false,
            });

            var createUser = new CreateUser { Email = "test@example.com", Password = "Password123", ConfirmPassword = "Password123", FullName = "Test User" };
            var mappedUser = new AppUser { Id = "user-id", Email = createUser.Email, PasswordHash = createUser.Password, EmailConfirmed = false };

            _validationServiceMock
                .Setup(v => v.ValidateAsync(createUser, _createUserValidatorMock.Object))
                .ReturnsAsync(new ServiceResponse { Success = true });
            _mapperMock.Setup(m => m.Map<AppUser>(createUser)).Returns(mappedUser);
            _userManagerMock.Setup(u => u.CreateUserAsync(mappedUser)).ReturnsAsync(true);
            _userManagerMock.Setup(u => u.GetUserByEmailAsync(createUser.Email)).ReturnsAsync(mappedUser);
            _roleManagerMock.Setup(r => r.AddUserToRoleAsync(mappedUser, "User")).ReturnsAsync(true);
            _userManagerMock.Setup(u => u.GenerateEmailConfirmationTokenAsync(mappedUser)).ReturnsAsync("confirmation-token");
            _userManagerMock.Setup(u => u.ConfirmEmailAsync(mappedUser, "confirmation-token")).ReturnsAsync(true);
            _emailServiceMock
                .Setup(e => e.SendEmailAsync(createUser.Email, It.IsAny<string>(), It.IsAny<string>()))
                .ThrowsAsync(new Exception("Email service error"));

            // Act
            var result = await authenticationService.CreateUser(createUser);

            // Assert
            Assert.NotNull(result);
            Assert.True(result.Success);
            Assert.Equal("User created successfully.", result.Message);
            _emailServiceMock.Verify(e => e.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
            _userManagerMock.Verify(u => u.ConfirmEmailAsync(mappedUser, "confirmation-token"), Times.Once);
        }

        [Fact]
        public async Task CreateUser_ReturnsError_WhenRoleAssignmentFails()
        {
            var nonStrict = CreateAuthenticationService(new IdentityConfirmationOptions { RequireConfirmedAccount = false, RequireConfirmedEmail = false });
            // Arrange
            var createUser = new CreateUser { Email = "test@example.com", Password = "Password123", ConfirmPassword = "Password123", FullName = "Test User" };
            var mappedUser = new AppUser { Email = createUser.Email, PasswordHash = createUser.Password };

            _validationServiceMock
                .Setup(v => v.ValidateAsync(createUser, _createUserValidatorMock.Object))
                .ReturnsAsync(new ServiceResponse { Success = true });
            _mapperMock.Setup(m => m.Map<AppUser>(createUser)).Returns(mappedUser);
            _userManagerMock.Setup(u => u.CreateUserAsync(mappedUser)).ReturnsAsync(true);
            _userManagerMock.Setup(u => u.GetUserByEmailAsync(createUser.Email)).ReturnsAsync(mappedUser);
            _roleManagerMock.Setup(r => r.AddUserToRoleAsync(mappedUser, "User")).ReturnsAsync(false);
            _userManagerMock.Setup(u => u.RemoveUserByEmail(createUser.Email)).ReturnsAsync(1);

            // Act
            var result = await nonStrict.CreateUser(createUser);

            // Assert
            Assert.NotNull(result);
            Assert.False(result.Success);
            Assert.Equal("Error occurred in creating account.", result.Message);
            _userManagerMock.Verify(u => u.RemoveUserByEmail(createUser.Email), Times.Once);
            _emailServiceMock.Verify(e => e.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task LoginUser_ShouldReturnSuccess_WhenCredentialsAreValid()
        {
            // Arrange
            var loginUser = new LoginUser { Email = "test@example.com", Password = "Password123" };
            var validationResult = new ServiceResponse { Success = true };
            var appUser = new AppUser
            {
                Id = "userId",
                Email = loginUser.Email,
                PasswordHash = loginUser.Password,
                EmailConfirmed = true
            };
            var claims = new List<Claim> { new(ClaimTypes.Name, "Test User"), new(ClaimTypes.Role, "User") };
            var accessToken = "accessToken";
            var refreshToken = "refreshToken";
            var storedRefreshToken = new RefreshToken { UserId = appUser.Id, TokenHash = "hashed-token" };

            _validationServiceMock
                .Setup(v => v.ValidateAsync(loginUser, this._loginUserValidatorMock.Object))
                .ReturnsAsync(validationResult);

            _mapperMock
                .Setup(m => m.Map<AppUser>(loginUser))
                .Returns(appUser);

            _userManagerMock
                .Setup(u => u.LoginUserAsync(appUser))
                .ReturnsAsync(new UserLoginResult(true));

            _userManagerMock
                .Setup(u => u.GetUserByEmailAsync(loginUser.Email))
                .ReturnsAsync(appUser);

            _userManagerMock
                .Setup(u => u.GetUserClaimsAsync(loginUser.Email))
                .ReturnsAsync(claims);

            _tokenManagerMock
                .Setup(t => t.GenerateAccessToken(claims))
                .Returns(accessToken);

            _tokenManagerMock
                .Setup(t => t.GetReFreshToken())
                .Returns(refreshToken);

            _tokenManagerMock
                .Setup(t => t.CreateRefreshToken(appUser.Id, refreshToken, null, null))
                .Returns(storedRefreshToken);

            _tokenManagerMock
                .Setup(t => t.AddRefreshTokenAsync(storedRefreshToken))
                .ReturnsAsync(1);

            // Act
            var result = await _authenticationService.LoginUser(loginUser);

            // Assert
            Assert.NotNull(result);
            Assert.True(result.Success);
            Assert.Equal("Login successful.", result.Message);
            Assert.Equal(accessToken, result.Token);
            Assert.Equal(refreshToken, result.RefreshToken);
        }


        [Fact]
        public async Task LoginUser_ReturnsError_WhenValidationFails()
        {
            // Arrange
            var user = new LoginUser { Email = "test@example.com", Password = "wrongpassword" };
            _validationServiceMock
                .Setup(v => v.ValidateAsync(user, _loginUserValidatorMock.Object))
                .ReturnsAsync(new ServiceResponse { Success = false, Message = "Validation failed." });

            // Act
            var result = await _authenticationService.LoginUser(user);

            // Assert
            Assert.NotNull(result);
            Assert.False(result.Success);
            Assert.Equal("Validation failed.", result.Message);
        }

        [Fact]
        public async Task LoginUser_ReturnsError_WhenLoginFails()
        {
            // Arrange
            var user = new LoginUser { Email = "test@example.com", Password = "wrongpassword" };
            var appUser = new AppUser { Email = user.Email, PasswordHash = user.Password };

            _validationServiceMock
                .Setup(v => v.ValidateAsync(user, _loginUserValidatorMock.Object))
                .ReturnsAsync(new ServiceResponse { Success = true });

            _mapperMock
                .Setup(m => m.Map<AppUser>(It.IsAny<LoginUser>()))
                .Returns(appUser);

            _userManagerMock
                .Setup(u => u.GetUserByEmailAsync(user.Email))
                .ReturnsAsync(appUser);

            _userManagerMock
                .Setup(u => u.LoginUserAsync(It.IsAny<AppUser>()))
                .ReturnsAsync(new UserLoginResult(false));

            // Act
            var result = await _authenticationService.LoginUser(user);

            // Assert
            Assert.NotNull(result);
            Assert.False(result.Success);
            Assert.Equal("Invalid credentials.", result.Message);
        }

        [Fact]
        public async Task LoginUser_ReturnsError_WhenAccountIsLockedOut()
        {
            // Arrange
            var user = new LoginUser { Email = "test@example.com", Password = "Password123" };
            var appUser = new AppUser { Id = "userId", Email = user.Email, EmailConfirmed = true };

            _validationServiceMock
                .Setup(v => v.ValidateAsync(user, _loginUserValidatorMock.Object))
                .ReturnsAsync(new ServiceResponse { Success = true });

            _mapperMock
                .Setup(m => m.Map<AppUser>(It.IsAny<LoginUser>()))
                .Returns(appUser);

            _userManagerMock
                .Setup(u => u.GetUserByEmailAsync(user.Email))
                .ReturnsAsync(appUser);

            _userManagerMock
                .Setup(u => u.LoginUserAsync(It.IsAny<AppUser>()))
                .ReturnsAsync(new UserLoginResult(false, true));

            // Act
            var result = await _authenticationService.LoginUser(user);

            // Assert
            Assert.NotNull(result);
            Assert.False(result.Success);
            Assert.Equal("Account is temporarily locked. Please try again later.", result.Message);
        }

        [Fact]
        public async Task LoginUser_ReturnsError_WhenIdentityDisallowsUnconfirmedEmail()
        {
            // Arrange
            var user = new LoginUser { Email = "test@example.com", Password = "Password123" };
            var appUser = new AppUser { Id = "userId", Email = user.Email, EmailConfirmed = false };

            _validationServiceMock
                .Setup(v => v.ValidateAsync(user, _loginUserValidatorMock.Object))
                .ReturnsAsync(new ServiceResponse { Success = true });

            _mapperMock
                .Setup(m => m.Map<AppUser>(It.IsAny<LoginUser>()))
                .Returns(appUser);

            _userManagerMock.Setup(u => u.GetUserByEmailAsync(user.Email)).ReturnsAsync(appUser);
            _userManagerMock.Setup(u => u.LoginUserAsync(It.IsAny<AppUser>())).ReturnsAsync(new UserLoginResult(false, false, true));
            _userManagerMock.Setup(u => u.GenerateEmailConfirmationTokenAsync(It.IsAny<AppUser>())).ReturnsAsync("valid_token");

            // Act
            var result = await _authenticationService.LoginUser(user);

            // Assert
            Assert.NotNull(result);
            Assert.False(result.Success);
            Assert.Equal("Email not confirmed. If eligible, confirmation delivery has been queued; requests are subject to delivery limits.", result.Message);
            _confirmationStoreMock.Verify(store => store.RequestDeliveryAsync(appUser.Id, user.Password), Times.Once);
            _emailServiceMock.Verify(e => e.SendEmailAsync(user.Email, "Confirm your email", It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task LoginUser_AllowsUnconfirmedEmail_WhenConfirmationIsDisabled()
        {
            // Arrange
            var authenticationService = CreateAuthenticationService(new IdentityConfirmationOptions
            {
                RequireConfirmedAccount = false,
                RequireConfirmedEmail = false,
            });

            var loginUser = new LoginUser { Email = "test@example.com", Password = "Password123" };
            var appUser = new AppUser
            {
                Id = "userId",
                Email = loginUser.Email,
                PasswordHash = loginUser.Password,
                EmailConfirmed = false,
            };
            var claims = new List<Claim> { new(ClaimTypes.Name, "Test User"), new(ClaimTypes.Role, "User") };
            var accessToken = "accessToken";
            var refreshToken = "refreshToken";
            var storedRefreshToken = new RefreshToken { UserId = appUser.Id, TokenHash = "hashed-token" };

            _validationServiceMock
                .Setup(v => v.ValidateAsync(loginUser, this._loginUserValidatorMock.Object))
                .ReturnsAsync(new ServiceResponse { Success = true });

            _mapperMock
                .Setup(m => m.Map<AppUser>(loginUser))
                .Returns(appUser);

            _userManagerMock
                .Setup(u => u.GetUserByEmailAsync(loginUser.Email))
                .ReturnsAsync(appUser);

            _userManagerMock
                .Setup(u => u.LoginUserAsync(appUser))
                .ReturnsAsync(new UserLoginResult(true));

            _userManagerMock
                .Setup(u => u.GetUserClaimsAsync(loginUser.Email))
                .ReturnsAsync(claims);

            _tokenManagerMock
                .Setup(t => t.GenerateAccessToken(claims))
                .Returns(accessToken);

            _tokenManagerMock
                .Setup(t => t.GetReFreshToken())
                .Returns(refreshToken);

            _tokenManagerMock
                .Setup(t => t.CreateRefreshToken(appUser.Id, refreshToken, null, null))
                .Returns(storedRefreshToken);

            _tokenManagerMock
                .Setup(t => t.AddRefreshTokenAsync(storedRefreshToken))
                .ReturnsAsync(1);

            // Act
            var result = await authenticationService.LoginUser(loginUser);

            // Assert
            Assert.NotNull(result);
            Assert.True(result.Success);
            Assert.Equal("Login successful.", result.Message);
            Assert.Equal(accessToken, result.Token);
            Assert.Equal(refreshToken, result.RefreshToken);
            _emailServiceMock.Verify(e => e.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task ReviveToken_DoesNotGenerateJwtBeforeConfirmedRotation()
        {
            var pending = new TaskCompletionSource<RefreshRotationResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _tokenManagerMock.Setup(manager => manager.RotateRefreshTokenAsync("presented", null, null, default)).Returns(pending.Task);
            var request = _authenticationService.ReviveToken("presented");
            _tokenManagerMock.Verify(manager => manager.GenerateAccessToken(It.IsAny<List<Claim>>()), Times.Never);
            var claims = new List<Claim> { new(ClaimTypes.Role, "User") };
            _tokenManagerMock.Setup(manager => manager.GenerateAccessToken(claims)).Returns("synthetic-access");
            pending.SetResult(new RefreshRotationResult("synthetic-replacement", claims));
            var result = await request;
            Assert.True(result.Success);
            Assert.Equal("synthetic-access", result.Token);
            Assert.Equal("synthetic-replacement", result.RefreshToken);
        }

        [Fact]
        public async Task ReviveToken_FailedAtomicRotationNeverGeneratesJwt()
        {
            _tokenManagerMock.Setup(manager => manager.RotateRefreshTokenAsync("presented", null, null, default))
                .ReturnsAsync((RefreshRotationResult?)null);
            var result = await _authenticationService.ReviveToken("presented");
            Assert.False(result.Success);
            Assert.True(string.IsNullOrEmpty(result.Token));
            Assert.True(string.IsNullOrEmpty(result.RefreshToken));
            _tokenManagerMock.Verify(manager => manager.GenerateAccessToken(It.IsAny<List<Claim>>()), Times.Never);
        }

        [Fact]
        public async Task ReviveToken_CancelledAfterRotationDoesNotGenerateJwt()
        {
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            _tokenManagerMock.Setup(manager => manager.RotateRefreshTokenAsync("presented", null, null, cancellation.Token))
                .ReturnsAsync(new RefreshRotationResult("synthetic", []));
            Assert.False((await _authenticationService.ReviveToken("presented", cancellationToken: cancellation.Token)).Success);
            _tokenManagerMock.Verify(manager => manager.GenerateAccessToken(It.IsAny<List<Claim>>()), Times.Never);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Logout_ReportsOnlyConfirmedSessionRevocation(bool committed)
        {
            _tokenManagerMock.Setup(manager => manager.RevokeRefreshSessionAsync("presented", null, default)).ReturnsAsync(committed);
            Assert.Equal(committed, (await _authenticationService.Logout("presented")).Success);
            _tokenManagerMock.Verify(manager => manager.RevokeRefreshSessionAsync("presented", null, default), Times.Once);
        }

        [Fact]
        public async Task ChangePassword_ShouldReturnSuccess_WhenPasswordIsChanged()
        {
            // Arrange
            var userId = "1";
            var changePasswordDto = new ChangePassword
                                        {
                                            CurrentPassword = "OldPassword123",
                                            NewPassword = "NewPassword123",
                                            ConfirmPassword = "NewPassword123"
                                        };
            var user = new AppUser { Id = userId, Email = "test@example.com" };
            var validationResult = new ServiceResponse { Success = true };
            _userManagerMock.Setup(um => um.GetUserByIdAsync(userId)).ReturnsAsync(user);
            _validationServiceMock.Setup(vs => vs.ValidateAsync(changePasswordDto, _changePasswordValidatorMock.Object)).ReturnsAsync(validationResult);
            _userManagerMock.Setup(um => um.ChangePasswordAsync(user, changePasswordDto.CurrentPassword, changePasswordDto.NewPassword)).ReturnsAsync(true);
            SetupPasswordChangeSession(userId, presentedRefreshToken: null, onChanged: PasswordChangeSessionResult.Revoked(false));

            // Act
            var result = await _authenticationService.ChangePassword(changePasswordDto, userId);

            // Assert
            Assert.True(result.Success);
            Assert.Equal("Password changed successfully.", result.Message);
            Assert.Null(result.Token);
            Assert.Null(result.RefreshToken);
            Assert.False(result.ClearRefreshCookie);
            _userManagerMock.Verify(um => um.ChangePasswordAsync(user, changePasswordDto.CurrentPassword, changePasswordDto.NewPassword), Times.Once);
            _accessTokenValidationCacheMock.Verify(cache => cache.Evict(userId, null), Times.Once);
        }

        [Fact]
        public async Task ChangePassword_WithPresentedSession_ReturnsRotatedCredentialAndFreshAccessToken()
        {
            var userId = "1";
            var dto = new ChangePassword { CurrentPassword = "OldPassword123", NewPassword = "NewPassword123", ConfirmPassword = "NewPassword123" };
            var user = new AppUser { Id = userId, Email = "test@example.com" };
            var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, userId) };
            _userManagerMock.Setup(um => um.GetUserByIdAsync(userId)).ReturnsAsync(user);
            _validationServiceMock.Setup(vs => vs.ValidateAsync(dto, _changePasswordValidatorMock.Object)).ReturnsAsync(new ServiceResponse { Success = true });
            _userManagerMock.Setup(um => um.ChangePasswordAsync(user, dto.CurrentPassword, dto.NewPassword)).ReturnsAsync(true);
            _tokenManagerMock.Setup(manager => manager.GenerateAccessToken(claims)).Returns("fresh-access-token");
            SetupPasswordChangeSession(userId, "presented-cookie", PasswordChangeSessionResult.Rotated("rotated-cookie", claims), "203.0.113.5", "agent");

            var result = await _authenticationService.ChangePassword(dto, userId, "presented-cookie", "203.0.113.5", "agent");

            Assert.True(result.Success);
            Assert.Equal("fresh-access-token", result.Token);
            Assert.Equal("rotated-cookie", result.RefreshToken);
            Assert.False(result.ClearRefreshCookie);
            _accessTokenValidationCacheMock.Verify(cache => cache.Evict(userId, null), Times.Once);
        }

        [Fact]
        public async Task ChangePassword_WhenSessionOutcomeIsUnknown_ReturnsNoCredentialAndClearsCookie()
        {
            var userId = "1";
            var dto = new ChangePassword { CurrentPassword = "OldPassword123", NewPassword = "NewPassword123", ConfirmPassword = "NewPassword123" };
            var user = new AppUser { Id = userId, Email = "test@example.com" };
            _userManagerMock.Setup(um => um.GetUserByIdAsync(userId)).ReturnsAsync(user);
            _validationServiceMock.Setup(vs => vs.ValidateAsync(dto, _changePasswordValidatorMock.Object)).ReturnsAsync(new ServiceResponse { Success = true });
            _userManagerMock.Setup(um => um.ChangePasswordAsync(user, dto.CurrentPassword, dto.NewPassword)).ReturnsAsync(true);
            SetupPasswordChangeSession(userId, "presented-cookie", PasswordChangeSessionResult.Failed);

            var result = await _authenticationService.ChangePassword(dto, userId, "presented-cookie");

            Assert.False(result.Success);
            Assert.Null(result.Token);
            Assert.Null(result.RefreshToken);
            Assert.True(result.ClearRefreshCookie);
            // The stamp may have been committed, so the cached state is dropped anyway.
            _accessTokenValidationCacheMock.Verify(cache => cache.Evict(userId, null), Times.Once);
        }

        private void SetupPasswordChangeSession(string userId, string? presentedRefreshToken, PasswordChangeSessionResult onChanged,
            string? ipAddress = null, string? userAgent = null)
        {
            // Mirrors the real contract: the password callback runs first, and a rejected
            // change never reaches session revocation or credential issuance.
            _tokenManagerMock
                .Setup(manager => manager.ChangePasswordAndRotateSessionAsync(userId, presentedRefreshToken,
                    It.IsAny<Func<Task<bool>>>(), ipAddress, userAgent, It.IsAny<CancellationToken>()))
                .Returns(async (string _, string? _, Func<Task<bool>> changePassword, string? _, string? _, CancellationToken _) =>
                    await changePassword() ? onChanged : PasswordChangeSessionResult.PasswordRejected);
        }

        [Fact]
        public async Task ChangePassword_ReturnsError_WhenUserNotFound()
        {
            // Arrange
            var changePasswordDto = new ChangePassword { CurrentPassword = "oldPassword", NewPassword = "newPassword", ConfirmPassword = "newPassword" };

            _userManagerMock
                .Setup(u => u.GetUserByIdAsync(It.IsAny<string>()))
                .ReturnsAsync((AppUser)null!);

            // Act
            var result = await _authenticationService.ChangePassword(changePasswordDto, "invalid-user-id");

            // Assert
            Assert.NotNull(result);
            Assert.False(result.Success);
            Assert.Equal("User not found.", result.Message);
        }


        [Fact]
        public async Task ChangePassword_ReturnsValidationError_WhenValidationFails()
        {
            // Arrange
            var changePasswordDto = new ChangePassword
                                        {
                                            CurrentPassword = "oldPassword",
                                            NewPassword = "newPassword",
                                            ConfirmPassword = "newPassword"
                                        };
            var user = new AppUser { Id = "userId", Email = "test@example.com" };

            _userManagerMock.Setup(u => u.GetUserByIdAsync("userId")).ReturnsAsync(user);

            _validationServiceMock
                .Setup(v => v.ValidateAsync(changePasswordDto, _changePasswordValidatorMock.Object))
                .ReturnsAsync(new ServiceResponse { Success = false, Message = "Validation failed" });

            // Act
            var result = await _authenticationService.ChangePassword(changePasswordDto, "userId");

            // Assert
            Assert.NotNull(result);
            Assert.False(result.Success);
            Assert.Equal("Validation failed", result.Message);
        }

        [Fact]
        public async Task ChangePassword_ReturnsError_WhenChangePasswordFails()
        {
            // Arrange
            var changePasswordDto = new ChangePassword
                                        {
                                            CurrentPassword = "oldPassword",
                                            NewPassword = "newPassword",
                                            ConfirmPassword = "newPassword"
                                        };
            var user = new AppUser { Id = "userId", Email = "test@example.com" };

            _userManagerMock.Setup(u => u.GetUserByIdAsync("userId")).ReturnsAsync(user);

            _validationServiceMock
                .Setup(v => v.ValidateAsync(changePasswordDto, _changePasswordValidatorMock.Object))
                .ReturnsAsync(new ServiceResponse { Success = true });

            _userManagerMock
                .Setup(u => u.ChangePasswordAsync(user, changePasswordDto.CurrentPassword, changePasswordDto.NewPassword))
                .ReturnsAsync(false);
            SetupPasswordChangeSession("userId", presentedRefreshToken: null, onChanged: PasswordChangeSessionResult.Revoked(false));

            // Act
            var result = await _authenticationService.ChangePassword(changePasswordDto, "userId");

            // Assert
            Assert.NotNull(result);
            Assert.False(result.Success);
            Assert.Equal("Error occurred while changing password.", result.Message);
            _accessTokenValidationCacheMock.Verify(cache => cache.Evict(It.IsAny<string>(), It.IsAny<string?>()), Times.Never);
        }

        [Fact]
        public async Task CheckPasswordAsync_ShouldReturnTrue_WhenPasswordIsCorrect()
        {
            // Arrange
            var user = new AppUser { Email = "test@example.com" };
            var password = "Password123";
            _userManagerMock.Setup(um => um.CheckPasswordAsync(user, password)).ReturnsAsync(true);

            // Act
            var result = await _authenticationService.CheckPasswordAsync(user, password);

            // Assert
            Assert.True(result);
        }

        [Fact]
        public async Task ConfirmEmail_WithValidToken_ReturnsSuccess()
        {
            // Arrange
            var userId = "user-id";
            var token = "valid-token";
            var user = new AppUser { Id = userId, Email = "test@example.com" };

            _userManagerMock.Setup(u => u.GetUserByIdAsync(userId))
                .ReturnsAsync(user);

            _userManagerMock.Setup(u => u.ConfirmEmailAsync(user, token))
                .ReturnsAsync(true);

            // Act
            var result = await _authenticationService.ConfirmEmail(userId, token);

            // Assert
            Assert.True(result.Success);
            Assert.Equal("Email confirmed successfully.", result.Message);
        }

        [Fact]
        public async Task ConfirmEmail_ReturnsError_WhenUserNotFound()
        {
            // Arrange
            var userId = "invalid_user_id";
            var token = "sample_token";

            _userManagerMock
                .Setup(u => u.GetUserByIdAsync(userId))
                .ReturnsAsync((AppUser)null!);

            // Act
            var result = await _authenticationService.ConfirmEmail(userId, token);

            // Assert
            Assert.NotNull(result);
            Assert.False(result.Success);
            Assert.Equal("Invalid user ID.", result.Message);
        }

        [Fact]
        public async Task ConfirmEmail_ReturnsError_WhenConfirmationFails()
        {
            // Arrange
            var userId = "valid_user_id";
            var token = "valid_token";
            var user = new AppUser { Id = userId, Email = "test@example.com" };

            _userManagerMock
                .Setup(u => u.GetUserByIdAsync(userId))
                .ReturnsAsync(user);

            _userManagerMock
                .Setup(u => u.ConfirmEmailAsync(user, token))
                .ReturnsAsync(false);

            // Act
            var result = await _authenticationService.ConfirmEmail(userId, token);

            // Assert
            Assert.NotNull(result);
            Assert.False(result.Success);
            Assert.Equal("Email confirmation failed.", result.Message);
        }

        [Fact]
        public async Task SendConfirmationEmail_SendsEmail()
        {
            // Arrange
            var email = "test@example.com";
            var confirmationLink = "http://example.com/confirm";

            // Act
            await _authenticationService.SendConfirmationEmail(email, confirmationLink);

            // Assert
            _emailServiceMock.Verify(e => e.SendEmailAsync(email, "Confirm your email", confirmationLink), Times.Once);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("customer@example.com")]
        [InlineData(" CUSTOMER@example.com ")]
        public async Task UpdateProfile_UpdatesNameAndPhone_WhenEmailIsOmittedOrUnchanged(string? email)
        {
            _userManagerMock.Setup(u => u.GetUserByIdAsync("user-1"))
                .ReturnsAsync(new AppUser { Id = "user-1", Email = "customer@example.com" });
            _userManagerMock.Setup(u => u.UpdateUserAsync("user-1", "New Name", "+359888000000", null))
                .ReturnsAsync(true);

            var result = await _authenticationService.UpdateProfile(
                "user-1",
                new UpdateProfile { FullName = "New Name", Email = email, PhoneNumber = "+359888000000" });

            Assert.True(result.Success, result.Message);
            _userManagerMock.Verify(u => u.UpdateUserAsync("user-1", "New Name", "+359888000000", null), Times.Once);
        }

        [Fact]
        public async Task UpdateProfile_RefusesADifferentEmail_WithoutUpdatingAnything()
        {
            _userManagerMock.Setup(u => u.GetUserByIdAsync("user-1"))
                .ReturnsAsync(new AppUser { Id = "user-1", Email = "customer@example.com" });

            var result = await _authenticationService.UpdateProfile(
                "user-1",
                new UpdateProfile { FullName = "New Name", Email = "attacker@example.com" });

            Assert.False(result.Success);
            Assert.Equal("Use Change email to change your email address.", result.Message);
            _userManagerMock.Verify(u => u.UpdateUserAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<DefaultShippingAddress?>()), Times.Never);
        }

        [Fact]
        public async Task UpdateProfile_SavesTheTrimmedDefaultAddress_AndClearsBlankFields()
        {
            _userManagerMock.Setup(u => u.GetUserByIdAsync("user-1"))
                .ReturnsAsync(new AppUser { Id = "user-1", Email = "customer@example.com" });
            DefaultShippingAddress? saved = null;
            _userManagerMock.Setup(u => u.UpdateUserAsync("user-1", "New Name", null, It.IsAny<DefaultShippingAddress?>()))
                .Callback((string _, string _, string? _, DefaultShippingAddress? address) => saved = address)
                .ReturnsAsync(true);

            var result = await _authenticationService.UpdateProfile("user-1", new UpdateProfile
            {
                FullName = "New Name",
                DefaultShippingAddress = new DefaultShippingAddress
                {
                    AddressLine1 = "  10 Test Street ",
                    AddressLine2 = "   ",
                    City = " Sofia",
                    PostalCode = "1000 ",
                    Country = "Bulgaria",
                },
            });

            Assert.True(result.Success, result.Message);
            Assert.Equal(
                new DefaultShippingAddress { AddressLine1 = "10 Test Street", City = "Sofia", PostalCode = "1000", Country = "Bulgaria" },
                saved);
        }

        [Fact]
        public async Task UpdateProfile_RejectsAnOverlongDefaultAddress_WithoutUpdatingAnything()
        {
            _userManagerMock.Setup(u => u.GetUserByIdAsync("user-1"))
                .ReturnsAsync(new AppUser { Id = "user-1", Email = "customer@example.com" });

            var result = await _authenticationService.UpdateProfile("user-1", new UpdateProfile
            {
                FullName = "New Name",
                DefaultShippingAddress = new DefaultShippingAddress { City = new string('c', OrderConstraints.ShippingCityMaxLength + 1) },
            });

            Assert.False(result.Success);
            Assert.Contains("City must be 100 characters or fewer.", result.Message);
            _userManagerMock.Verify(u => u.UpdateUserAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<DefaultShippingAddress?>()), Times.Never);
        }

        [Fact]
        public async Task GetProfile_ReturnsTheSavedContactAndAddress_AndNullForAMissingUser()
        {
            _userManagerMock.Setup(u => u.GetUserByIdAsync("user-1")).ReturnsAsync(new AppUser
            {
                Id = "user-1",
                FullName = "Customer",
                Email = "customer@example.com",
                PhoneNumber = "+359888000000",
                ShippingAddressLine1 = "10 Test Street",
                ShippingCity = "Sofia",
            });

            var profile = await _authenticationService.GetProfile("user-1");

            Assert.NotNull(profile);
            Assert.Equal(("Customer", "customer@example.com", "+359888000000"), (profile.FullName, profile.Email, profile.PhoneNumber));
            Assert.Equal(new DefaultShippingAddress { AddressLine1 = "10 Test Street", City = "Sofia" }, profile.DefaultShippingAddress);
            Assert.Null(await _authenticationService.GetProfile("missing"));
        }
    }
}
