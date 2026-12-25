namespace BlazorShop.Web.Shared.Services
{
    using System.Net.Http.Json;
    using System.Web;

    using BlazorShop.Web.Shared.Helper.Contracts;
    using BlazorShop.Web.Shared.Models;
    using BlazorShop.Web.Shared.Models.Authentication;
    using BlazorShop.Web.Shared.Services.Contracts;

    public class AuthenticationService : IAuthenticationService
    {
        private readonly IHttpClientHelper _httpClientHelper;
        private readonly IApiCallHelper _apiCallHelper;

        public AuthenticationService(IHttpClientHelper httpClientHelper, IApiCallHelper apiCallHelper)
        {
            _httpClientHelper = httpClientHelper;
            _apiCallHelper = apiCallHelper;
        }

        public async Task<ServiceResponse> CreateUser(CreateUser user)
        {
            var client = await _httpClientHelper.GetPrivateClientAsync();
            var currentApiCall = new ApiCall
            {
                Route = Constant.Authentication.Register,
                Type = Constant.ApiCallType.Post,
                Client = client,
                Id = null!,
                Model = user,
            };

            var result = await _apiCallHelper.ApiCallTypeCall<CreateUser>(currentApiCall);

            if (result == null || !result.IsSuccessStatusCode)
            {
                var errorResponse = result?.Content != null
                                        ? await result.Content.ReadFromJsonAsync<ServiceResponse>()
                                        : null;

                return errorResponse ?? new ServiceResponse { Success = false, Message = "Connection error" };
            }

            return await _apiCallHelper.GetServiceResponse<ServiceResponse>(result);
        }

        public async Task<LoginResponse> LoginUser(LoginUser user)
        {
            var client = _httpClientHelper.GetPublicClient();
            var currentApiCall = new ApiCall
            {
                Route = Constant.Authentication.Login,
                Type = Constant.ApiCallType.Post,
                Client = client,
                Id = null!,
                Model = user,
            };

            var result = await _apiCallHelper.ApiCallTypeCall<LoginUser>(currentApiCall);

            if (result is null || !result.IsSuccessStatusCode)
            {
                string errorMessage = "An error occurred.";
                LoginResponse? errorResponse = null;

                if (result?.Content != null)
                {
                    try
                    {
                        errorResponse = await result.Content.ReadFromJsonAsync<LoginResponse>();
                        if (errorResponse != null && !string.IsNullOrWhiteSpace(errorResponse.Message))
                        {
                            errorMessage = errorResponse.Message;
                        }
                    }
                    catch (Exception)
                    {
                        errorMessage = await result.Content.ReadAsStringAsync();
                    }
                }

                var passwordChangeTicket = errorResponse?.RequiresPasswordChange == true
                    && !string.IsNullOrWhiteSpace(errorResponse.PasswordChangeTicket)
                        ? errorResponse.PasswordChangeTicket
                        : null;
                return new LoginResponse(Message: errorMessage)
                {
                    RequiresPasswordChange = passwordChangeTicket is not null,
                    PasswordChangeTicket = passwordChangeTicket,
                };
            }

            return await _apiCallHelper.GetServiceResponse<LoginResponse>(result);
        }

        public async Task<DemoSessionModel> StartDemoSession(string role)
        {
            var client = _httpClientHelper.GetPublicClient();

            try
            {
                using var response = await client.PostAsJsonAsync(Constant.Authentication.StartDemo, new { role });
                var result = await response.Content.ReadFromJsonAsync<DemoSessionModel>();

                if (result is not null)
                {
                    return result;
                }

                return new DemoSessionModel { Message = "Unable to start the demo workspace." };
            }
            catch (Exception)
            {
                return new DemoSessionModel { Message = "Unable to connect to the demo service." };
            }
        }

        public async Task<QueryResult<LoginResponse>> ReviveToken()
        {
            var client = _httpClientHelper.GetPublicClient();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var currentApiCall = new ApiCall
            {
                Route = Constant.Authentication.ReviveToke,
                Type = Constant.ApiCallType.Post,
                Client = client,
                CancellationToken = deadline.Token,
            };

            var result = await _apiCallHelper.ApiCallTypeCall<Unit>(currentApiCall);

            return await _apiCallHelper.GetQueryResult<LoginResponse>(
                result,
                this._apiCallHelper.ConnectionError().Message);
        }

        public async Task<ServiceResponse> Logout()
        {
            var client = _httpClientHelper.GetPublicClient();
            var currentApiCall = new ApiCall
            {
                Route = Constant.Authentication.Logout,
                Type = Constant.ApiCallType.Post,
                Client = client,
            };

            var result = await _apiCallHelper.ApiCallTypeCall<Unit>(currentApiCall);

            var logoutResult = result is null || !result.IsSuccessStatusCode
                ? _apiCallHelper.ConnectionError()
                : await _apiCallHelper.GetServiceResponse<ServiceResponse>(result);

            try
            {
                await client.DeleteAsync(Constant.Authentication.EndDemo);
            }
            catch (Exception)
            {
                // Local authentication cleanup still runs when the optional demo reset call is unavailable.
            }

            return logoutResult;
        }

        public async Task<ServiceResponse> ChangePassword(PasswordChangeModel changePasswordDto)
        {
            var client = await _httpClientHelper.GetPrivateClientAsync();
            var currentApiCall = new ApiCall
            {
                Route = Constant.Authentication.ChangePassword,
                Type = Constant.ApiCallType.Post,
                Client = client,
                Id = null!,
                Model = changePasswordDto,
            };

            var result = await _apiCallHelper.ApiCallTypeCall<PasswordChangeModel>(currentApiCall);

            // 400 and 429 carry a message for the user.
            return result is null || !result.IsSuccessStatusCode
                       ? await ReadFailureAsync(result)
                       : await _apiCallHelper.GetServiceResponse<ServiceResponse>(result);
        }

        public async Task<ServiceResponse> CompleteRequiredPasswordChange(string ticket, PasswordChangeModel model)
        {
            // Anonymous: the user has no session until the required password change is done.
            var client = _httpClientHelper.GetPublicClient();
            var currentApiCall = new ApiCall
            {
                Route = Constant.Authentication.RequiredPasswordChange,
                Type = Constant.ApiCallType.Post,
                Client = client,
                Id = null!,
                Model = new
                {
                    ticket,
                    currentPassword = model.CurrentPassword,
                    newPassword = model.NewPassword,
                    confirmPassword = model.ConfirmPassword,
                },
            };

            var result = await _apiCallHelper.ApiCallTypeCall<object>(currentApiCall);
            if (result is null || !result.IsSuccessStatusCode)
            {
                try
                {
                    var errorResponse = result?.Content is null ? null : await result.Content.ReadFromJsonAsync<ServiceResponse>();
                    if (errorResponse is not null && !string.IsNullOrWhiteSpace(errorResponse.Message))
                    {
                        return errorResponse with { Success = false };
                    }
                }
                catch (Exception)
                {
                    // Fall through to the connection error below.
                }

                return _apiCallHelper.ConnectionError();
            }

            return await _apiCallHelper.GetServiceResponse<ServiceResponse>(result);
        }

        public async Task<ServiceResponse> ConfirmEmail(string userId, string token)
        {
            var client = _httpClientHelper.GetPublicClient();
            var currentApiCall = new ApiCall
            {
                Route = $"{Constant.Authentication.ConfirmEmail}?userId={HttpUtility.UrlEncode(userId)}&token={HttpUtility.UrlEncode(token)}",
                Type = Constant.ApiCallType.Get,
                Client = client,
            };

            var result = await _apiCallHelper.ApiCallTypeCall<Unit>(currentApiCall);

            return result is null || !result.IsSuccessStatusCode
                       ? _apiCallHelper.ConnectionError()
                       : await _apiCallHelper.GetServiceResponse<ServiceResponse>(result);
        }

        public async Task<QueryResult<UserProfileModel>> GetProfile()
        {
            var client = await _httpClientHelper.GetPrivateClientAsync();
            var currentApiCall = new ApiCall
            {
                Route = Constant.Authentication.Profile,
                Type = Constant.ApiCallType.Get,
                Client = client,
            };

            var result = await _apiCallHelper.ApiCallTypeCall<Unit>(currentApiCall);
            return await _apiCallHelper.GetQueryResult<UserProfileModel>(
                result,
                "We couldn't load your profile right now. Please try again.");
        }

        public async Task<ServiceResponse> UpdateProfile(UpdateProfileModel model)
        {
            var client = await _httpClientHelper.GetPrivateClientAsync();
            var currentApiCall = new ApiCall
            {
                Route = Constant.Authentication.UpdateProfile,
                Type = Constant.ApiCallType.Post,
                Client = client,
                Id = null!,
                Model = model,
            };

            var result = await _apiCallHelper.ApiCallTypeCall<UpdateProfileModel>(currentApiCall);

            // 400 and 429 carry a message for the user.
            return result is null || !result.IsSuccessStatusCode
                ? await ReadFailureAsync(result)
                : await _apiCallHelper.GetServiceResponse<ServiceResponse>(result);
        }

        public async Task<ServiceResponse> RequestEmailChangeAsync(EmailChangeRequestModel model)
        {
            ArgumentNullException.ThrowIfNull(model);
            var client = await _httpClientHelper.GetPrivateClientAsync();
            var currentApiCall = new ApiCall
            {
                Route = Constant.Authentication.RequestEmailChange,
                Type = Constant.ApiCallType.Post,
                Client = client,
                Id = null!,
                Model = new { newEmail = model.NewEmail.Trim(), currentPassword = model.CurrentPassword },
            };

            var result = await _apiCallHelper.ApiCallTypeCall<object>(currentApiCall);

            // 202 Accepted: the link was sent. 400, 409 and 503 carry a message for the user.
            return result is null || !result.IsSuccessStatusCode
                ? await ReadFailureAsync(result)
                : await _apiCallHelper.GetServiceResponse<ServiceResponse>(result);
        }

        public async Task<ServiceResponse> ConfirmEmailChangeAsync(EmailChangeConfirmationModel model)
        {
            ArgumentNullException.ThrowIfNull(model);

            // Anonymous (the link may be opened on any device, signed in or not); the credential
            // travels in the body, never in the route or a query string.
            var client = _httpClientHelper.GetPublicClient();
            var currentApiCall = new ApiCall
            {
                Route = Constant.Authentication.ConfirmEmailChange,
                Type = Constant.ApiCallType.Post,
                Client = client,
                Id = null!,
                Model = new { userId = model.UserId, newEmail = model.NewEmail, token = model.Token },
            };

            var result = await _apiCallHelper.ApiCallTypeCall<object>(currentApiCall);

            return result is null || !result.IsSuccessStatusCode
                ? await ReadFailureAsync(result)
                : await _apiCallHelper.GetServiceResponse<ServiceResponse>(result);
        }

        private async Task<ServiceResponse> ReadFailureAsync(HttpResponseMessage? result)
        {
            try
            {
                var errorResponse = result?.Content is null ? null : await result.Content.ReadFromJsonAsync<ServiceResponse>();
                if (errorResponse is not null && !string.IsNullOrWhiteSpace(errorResponse.Message))
                {
                    return errorResponse with { Success = false };
                }
            }
            catch (Exception)
            {
                // Not a JSON message: fall through to the connection error below.
            }

            return _apiCallHelper.ConnectionError();
        }
    }
}
