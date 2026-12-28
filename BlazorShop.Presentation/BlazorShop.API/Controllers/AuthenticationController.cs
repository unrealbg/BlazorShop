namespace BlazorShop.API.Controllers
{
    using BlazorShop.API.Options;
    using BlazorShop.API.RateLimiting;
    using BlazorShop.Application.DTOs;
    using System.Security.Claims;

    using BlazorShop.Application.DTOs.UserIdentity;
    using BlazorShop.Application.Services.Contracts.Authentication;

    using Microsoft.AspNetCore.Authorization;
    using Microsoft.AspNetCore.Mvc;
    using Microsoft.AspNetCore.RateLimiting;
    using Microsoft.Extensions.Options;

    [Route("api/[controller]")]
    [ApiController]
    public class AuthenticationController : ControllerBase
    {
        private readonly IAuthenticationService _authenticationService;
        private readonly ApiRuntimeOptions _runtimeOptions;

        public AuthenticationController(IAuthenticationService authenticationService, IOptions<ApiRuntimeOptions> runtimeOptions)
        {
            _authenticationService = authenticationService;
            _runtimeOptions = runtimeOptions.Value;
        }

        /// <summary>
        /// Create a new user
        /// </summary>
        /// <param name="user">The user object </param>
        /// <returns>The result of the creation </returns>
        [HttpPost("create")]
        [EnableRateLimiting("AuthApi")]
        public async Task<IActionResult> CreateUser(CreateUser user)
        {
            var result = await _authenticationService.CreateUser(user);
            return result.Success ? this.Ok(result) : this.BadRequest(result);
        }

        /// <summary>
        /// Login a user
        /// </summary>
        /// <param name="user">The user object </param>
        /// <returns>The result of the login </returns>
        [HttpPost("login")]
        [EnableRateLimiting("AuthApi")]
        [ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
        public async Task<IActionResult> LoginUser(LoginUser user)
        {
            var result = await _authenticationService.LoginUser(user, GetClientIpAddress(), GetUserAgent());

            if (!result.Success)
            {
                return this.BadRequest(SanitizeLoginResponse(result));
            }

            if (string.IsNullOrWhiteSpace(result.RefreshToken))
            {
                return this.StatusCode(StatusCodes.Status500InternalServerError, new LoginResponse { Message = "Error occurred in login." });
            }

            AppendRefreshTokenCookie(result.RefreshToken);
            return this.Ok(SanitizeLoginResponse(result));
        }

        /// <summary>
        /// Refresh the token using the refresh-token cookie.
        /// </summary>
        /// <returns>The result of the refresh </returns>
        [HttpPost("refresh-token")]
        [EnableRateLimiting("AuthApi")]
        [ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
        public async Task<IActionResult> RefreshToken()
        {
            if (!Request.Cookies.TryGetValue(GetRefreshTokenCookieName(), out var refreshToken)
                || string.IsNullOrWhiteSpace(refreshToken))
            {
                DeleteRefreshTokenCookie();
                return this.BadRequest(new LoginResponse { Message = "Invalid token." });
            }

            var result = await _authenticationService.ReviveToken(refreshToken, GetClientIpAddress(), GetUserAgent(), HttpContext.RequestAborted);

            if (!result.Success)
            {
                DeleteRefreshTokenCookie();
                return this.BadRequest(SanitizeLoginResponse(result));
            }

            if (string.IsNullOrWhiteSpace(result.RefreshToken))
            {
                DeleteRefreshTokenCookie();
                return this.StatusCode(StatusCodes.Status500InternalServerError, new LoginResponse { Message = "Error occurred in login." });
            }

            AppendRefreshTokenCookie(result.RefreshToken);
            return this.Ok(SanitizeLoginResponse(result));
        }

        /// <summary>
        /// Logout the current browser session by revoking the refresh-token cookie.
        /// </summary>
        /// <returns>The result of the logout operation.</returns>
        [HttpPost("logout")]
        [EnableRateLimiting("AuthApi")]
        [ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
        public async Task<IActionResult> Logout()
        {
            Request.Cookies.TryGetValue(GetRefreshTokenCookieName(), out var refreshToken);
            var result = await _authenticationService.Logout(refreshToken ?? string.Empty, GetClientIpAddress());

            DeleteRefreshTokenCookie();
            return this.Ok(result);
        }

        /// <summary>
        /// Change the password of the user
        /// </summary>
        /// <param name="dto"></param>
        /// <returns> The result of the change </returns>
        [HttpPost("change-password")]
        [Authorize(Roles = "User, Admin")]
        [UserRateLimit(UserRateLimitPolicies.Credential)]
        [ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
        public async Task<IActionResult> ChangePassword([FromBody] ChangePassword dto)
        {
            var userId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userId))
            {
                return this.Unauthorized();
            }

            Request.Cookies.TryGetValue(GetRefreshTokenCookieName(), out var refreshToken);
            var result = await _authenticationService.ChangePassword(
                dto,
                userId,
                refreshToken,
                GetClientIpAddress(),
                GetUserAgent(),
                HttpContext.RequestAborted);

            if (result.ClearRefreshCookie)
            {
                DeleteRefreshTokenCookie();
            }

            if (!result.Success)
            {
                return this.BadRequest(new ServiceResponse(false, result.Message));
            }

            if (!string.IsNullOrWhiteSpace(result.RefreshToken))
            {
                AppendRefreshTokenCookie(result.RefreshToken);
            }

            // Additive payload: existing clients keep reading success/message; a client that
            // continues the session adopts the fresh access token bound to the new stamp.
            return this.Ok(new ServiceResponse(true, result.Message)
            {
                Payload = string.IsNullOrWhiteSpace(result.Token) ? null : new PasswordChangeSession(result.Token),
            });
        }


        /// <summary>
        /// Completes a password change an administrator required, using the single-use ticket the
        /// login response returned after verifying the current password. Issues no session.
        /// </summary>
        /// <param name="request">The ticket and the current and new passwords.</param>
        /// <returns>The result of the password change.</returns>
        [HttpPost("required-password-change")]
        [AllowAnonymous]
        [EnableRateLimiting("AuthApi")]
        [ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
        public async Task<IActionResult> CompleteRequiredPasswordChange([FromBody] CompleteRequiredPasswordChange request)
        {
            var result = await _authenticationService.CompleteRequiredPasswordChange(
                request,
                GetClientIpAddress(),
                HttpContext.RequestAborted);
            return result.Success ? this.Ok(result) : this.BadRequest(result);
        }

        /// <summary>
        ///  Confirm the email of the user
        /// </summary>
        /// <param name="userId"></param>
        /// <param name="token"></param>
        /// <returns> The result of the confirmation </returns>
        [HttpGet("confirm-email")]
        public async Task<IActionResult> ConfirmEmail(string userId, string token)
        {
            var response = await _authenticationService.ConfirmEmail(userId, token);

            if (!response.Success)
            {
                return this.BadRequest(response);
            }

            return this.Ok(response);
        }

        /// <summary>
        /// Get the signed-in user's own profile, including the default shipping address
        /// </summary>
        /// <returns> The profile </returns>
        [HttpGet("profile")]
        [Authorize(Roles = "User, Admin")]
        [ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
        public async Task<IActionResult> GetProfile()
        {
            var userId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userId))
            {
                return this.Unauthorized();
            }

            var profile = await _authenticationService.GetProfile(userId);
            return profile is null ? this.NotFound() : this.Ok(profile);
        }

        /// <summary>
        /// Update the profile of the user
        /// </summary>
        /// <param name="dto"></param>
        /// <returns> The result of the update </returns>
        [HttpPost("update-profile")]
        [Authorize(Roles = "User, Admin")]
        [UserRateLimit(UserRateLimitPolicies.Credential)]
        public async Task<IActionResult> UpdateProfile([FromBody] UpdateProfile dto)
        {
            var userId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userId))
            {
                return this.Unauthorized();
            }

            var result = await _authenticationService.UpdateProfile(userId, dto);
            return result.Success ? this.Ok(result) : this.BadRequest(result);
        }

        /// <summary>
        /// Sends a confirmation link to a new sign-in email after the current password is checked.
        /// The email changes only when the link is confirmed.
        /// </summary>
        [HttpPost("change-email/request")]
        [Authorize(Roles = "User, Admin")]
        [UserRateLimit(UserRateLimitPolicies.Credential)]
        [ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
        public async Task<IActionResult> RequestEmailChange(
            [FromBody] RequestEmailChange request,
            [FromServices] IEmailChangeService emailChangeService,
            CancellationToken cancellationToken)
        {
            var userId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userId))
            {
                return this.Unauthorized();
            }

            return ToEmailChangeResult(await emailChangeService.RequestAsync(userId, request, cancellationToken));
        }

        /// <summary>
        /// Confirms a change-email link. Anonymous (the link may be opened on any device); the
        /// values arrive in the body, never in the URL. Every session of the account ends.
        /// </summary>
        [HttpPost("change-email/confirm")]
        [AllowAnonymous]
        [EnableRateLimiting("AuthApi")]
        [ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
        public async Task<IActionResult> ConfirmEmailChange(
            [FromBody] ConfirmEmailChange request,
            [FromServices] IEmailChangeService emailChangeService,
            CancellationToken cancellationToken)
        {
            return ToEmailChangeResult(await emailChangeService.ConfirmAsync(request, GetClientIpAddress(), cancellationToken));
        }

        private IActionResult ToEmailChangeResult(EmailChangeResult result)
        {
            var response = new ServiceResponse(result.Success, result.Message);
            return result.Outcome switch
            {
                EmailChangeOutcome.Requested => this.Accepted(response),
                EmailChangeOutcome.Changed => this.Ok(response),
                EmailChangeOutcome.Conflict => this.Conflict(response),
                EmailChangeOutcome.Unavailable => this.StatusCode(StatusCodes.Status503ServiceUnavailable, response),
                _ => this.BadRequest(response),
            };
        }

        private void AppendRefreshTokenCookie(string refreshToken)
        {
            Response.Cookies.Append(GetRefreshTokenCookieName(), refreshToken, CreateRefreshTokenCookieOptions());
        }

        private void DeleteRefreshTokenCookie()
        {
            Response.Cookies.Delete(GetRefreshTokenCookieName(), CreateRefreshTokenCookieOptions());
        }

        private CookieOptions CreateRefreshTokenCookieOptions()
        {
            return new CookieOptions
            {
                HttpOnly = true,
                Secure = true,
                SameSite = GetRefreshTokenCookieSameSiteMode(),
                IsEssential = true,
                Path = "/",
                MaxAge = TimeSpan.FromDays(GetRefreshTokenLifetimeDays())
            };
        }

        private string GetRefreshTokenCookieName()
        {
            return string.IsNullOrWhiteSpace(_runtimeOptions.Security.RefreshTokenCookieName)
                ? "__Host-blazorshop-refresh"
                : _runtimeOptions.Security.RefreshTokenCookieName;
        }

        private SameSiteMode GetRefreshTokenCookieSameSiteMode()
        {
            return Enum.TryParse<SameSiteMode>(_runtimeOptions.Security.RefreshTokenCookieSameSite, ignoreCase: true, out var sameSiteMode)
                ? sameSiteMode
                : SameSiteMode.Strict;
        }

        private int GetRefreshTokenLifetimeDays()
        {
            return _runtimeOptions.Security.RefreshTokenLifetimeDays > 0
                ? _runtimeOptions.Security.RefreshTokenLifetimeDays
                : 14;
        }

        private string? GetClientIpAddress()
        {
            return HttpContext.Connection.RemoteIpAddress?.ToString();
        }

        private string? GetUserAgent()
        {
            return Request.Headers.UserAgent.ToString();
        }

        private static LoginResponse SanitizeLoginResponse(LoginResponse response)
        {
            // The refresh credential travels only in the HttpOnly cookie. A password-change ticket
            // is returned only on the verified required-change path, never with a token.
            return response.RequiresPasswordChange
                ? response with { RefreshToken = string.Empty, Token = string.Empty }
                : response with { RefreshToken = string.Empty, PasswordChangeTicket = null };
        }
    }
}
