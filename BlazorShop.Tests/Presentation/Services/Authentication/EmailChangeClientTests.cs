namespace BlazorShop.Tests.Presentation.Services.Authentication
{
    using System.Net;
    using System.Net.Http.Json;
    using System.Text.Json;

    using BlazorShop.Web.Shared;
    using BlazorShop.Web.Shared.Helper.Contracts;
    using BlazorShop.Web.Shared.Models;
    using BlazorShop.Web.Shared.Models.Authentication;
    using BlazorShop.Web.Shared.Services;

    using Moq;

    using Xunit;

    public sealed class EmailChangeClientTests
    {
        private readonly Mock<IHttpClientHelper> _clients = new();
        private readonly Mock<IApiCallHelper> _api = new();
        private readonly HttpClient _privateClient = new();
        private readonly HttpClient _publicClient = new();
        private readonly AuthenticationService _service;
        private ApiCall? _sent;

        public EmailChangeClientTests()
        {
            _clients.Setup(clients => clients.GetPrivateClientAsync()).ReturnsAsync(_privateClient);
            _clients.Setup(clients => clients.GetPublicClient()).Returns(_publicClient);
            _api.Setup(api => api.ConnectionError()).Returns(new ServiceResponse(Message: "Error occurred while connecting to the server"));
            _service = new AuthenticationService(_clients.Object, _api.Object);
        }

        [Fact]
        public async Task RequestEmailChange_Accepted_PostsTheTrimmedAddressAndPasswordWithThePrivateClient()
        {
            var accepted = Respond(HttpStatusCode.Accepted);
            _api.Setup(api => api.GetServiceResponse<ServiceResponse>(accepted))
                .ReturnsAsync(new ServiceResponse(true, "Check your new email address to confirm the change."));

            var result = await _service.RequestEmailChangeAsync(new EmailChangeRequestModel { NewEmail = "  new@example.com ", CurrentPassword = "Current123!" });

            Assert.True(result.Success);
            Assert.Equal("Check your new email address to confirm the change.", result.Message);
            Assert.NotNull(_sent);
            Assert.Equal(Constant.Authentication.RequestEmailChange, _sent.Route);
            Assert.Equal(Constant.ApiCallType.Post, _sent.Type);
            Assert.Same(_privateClient, _sent.Client);
            var body = JsonSerializer.SerializeToElement(_sent.Model);
            Assert.Equal("new@example.com", body.GetProperty("newEmail").GetString());
            Assert.Equal("Current123!", body.GetProperty("currentPassword").GetString());
            _clients.Verify(clients => clients.GetPublicClient(), Times.Never);
        }

        [Theory]
        [InlineData(HttpStatusCode.BadRequest, "The current password is incorrect.")]
        [InlineData(HttpStatusCode.Conflict, "This email address is already in use.")]
        [InlineData(HttpStatusCode.ServiceUnavailable, "Changing your email requires email delivery, which is currently disabled.")]
        [InlineData(HttpStatusCode.TooManyRequests, "Too many requests. Please try again later.")]
        public async Task RequestEmailChange_Failure_ReturnsTheServerMessage(HttpStatusCode status, string message)
        {
            Respond(status, new { success = false, message });

            var result = await _service.RequestEmailChangeAsync(new EmailChangeRequestModel { NewEmail = "new@example.com", CurrentPassword = "x" });

            Assert.False(result.Success);
            Assert.Equal(message, result.Message);
        }

        [Fact]
        public async Task RequestEmailChange_WithoutAReadableMessage_ReturnsTheConnectionError()
        {
            _api.Setup(api => api.ApiCallTypeCall<object>(It.IsAny<ApiCall>())).ReturnsAsync((HttpResponseMessage)null!);

            var result = await _service.RequestEmailChangeAsync(new EmailChangeRequestModel { NewEmail = "new@example.com", CurrentPassword = "x" });

            Assert.False(result.Success);
            Assert.Equal("Error occurred while connecting to the server", result.Message);
        }

        [Fact]
        public async Task ConfirmEmailChange_PostsTheLinkValuesInTheBodyWithThePublicClient()
        {
            var ok = Respond(HttpStatusCode.OK);
            _api.Setup(api => api.GetServiceResponse<ServiceResponse>(ok))
                .ReturnsAsync(new ServiceResponse(true, "Email changed. Sign in with your new email address."));

            var result = await _service.ConfirmEmailChangeAsync(new EmailChangeConfirmationModel { UserId = "user-1", NewEmail = "new@example.com", Token = "tok+/=" });

            Assert.True(result.Success);
            Assert.NotNull(_sent);
            Assert.Equal(Constant.Authentication.ConfirmEmailChange, _sent.Route);
            Assert.DoesNotContain("?", _sent.Route);
            Assert.Equal(Constant.ApiCallType.Post, _sent.Type);
            Assert.Same(_publicClient, _sent.Client);
            var body = JsonSerializer.SerializeToElement(_sent.Model);
            Assert.Equal("user-1", body.GetProperty("userId").GetString());
            Assert.Equal("new@example.com", body.GetProperty("newEmail").GetString());
            Assert.Equal("tok+/=", body.GetProperty("token").GetString());
            _clients.Verify(clients => clients.GetPrivateClientAsync(), Times.Never);
        }

        [Fact]
        public async Task ConfirmEmailChange_Failure_IsNotASuccess()
        {
            Respond(HttpStatusCode.BadRequest, new { success = false, message = "The email change link is invalid or has expired." });

            var result = await _service.ConfirmEmailChangeAsync(new EmailChangeConfirmationModel { UserId = "u", NewEmail = "n@example.com", Token = "t" });

            Assert.False(result.Success);
            Assert.Equal("The email change link is invalid or has expired.", result.Message);
        }

        [Fact]
        public void TryParseFragment_ReadsPercentEncodedValuesAndKeepsPlusSigns()
        {
            var parsed = EmailChangeConfirmationModel.TryParseFragment(
                "https://shop.test/confirm-email-change#userId=user%2D1&email=new%2Btag%40example.com&token=a+b%2Fc%3D",
                out var model);

            Assert.True(parsed);
            Assert.Equal("user-1", model.UserId);
            Assert.Equal("new+tag@example.com", model.NewEmail);
            Assert.Equal("a+b/c=", model.Token);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("https://shop.test/confirm-email-change")]
        [InlineData("https://shop.test/confirm-email-change#")]
        [InlineData("https://shop.test/confirm-email-change?userId=u&email=e%40x.test&token=t")]
        [InlineData("https://shop.test/confirm-email-change#userId=u&email=e%40x.test")]
        [InlineData("https://shop.test/confirm-email-change#userId=&email=e%40x.test&token=t")]
        [InlineData("https://shop.test/confirm-email-change#userId=u&email=%20&token=t")]
        public void TryParseFragment_RejectsMissingOrBrokenValues(string? uri)
        {
            Assert.False(EmailChangeConfirmationModel.TryParseFragment(uri, out _));
        }

        private HttpResponseMessage Respond(HttpStatusCode status, object? body = null)
        {
            var response = new HttpResponseMessage(status) { Content = body is null ? null : JsonContent.Create(body) };
            _api.Setup(api => api.ApiCallTypeCall<object>(It.IsAny<ApiCall>()))
                .Callback<ApiCall>(call => _sent = call)
                .ReturnsAsync(response);
            return response;
        }
    }
}
