namespace BlazorShop.Tests.Presentation.API
{
    using System.Net;
    using System.Net.Http.Json;
    using System.Security.Claims;
    using System.Text.Encodings.Web;
    using System.Text.Json;

    using BlazorShop.API.Controllers;
    using BlazorShop.API.Options;
    using BlazorShop.API.RateLimiting;
    using BlazorShop.Application.DTOs;
    using BlazorShop.Application.DTOs.Payment;
    using BlazorShop.Application.DTOs.UserIdentity;
    using AppAuthenticationService = BlazorShop.Application.Services.Contracts.Authentication.IAuthenticationService;
    using BlazorShop.Application.Services.Contracts.Authentication;
    using BlazorShop.Application.Services.Contracts.Demo;
    using BlazorShop.Application.Services.Contracts.Payment;
    using BlazorShop.Domain.Contracts.Payment;

    using Microsoft.AspNetCore.Authentication;
    using Microsoft.AspNetCore.Builder;
    using Microsoft.AspNetCore.Hosting;
    using Microsoft.AspNetCore.Http;
    using Microsoft.AspNetCore.TestHost;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;

    using Moq;

    using Xunit;

    public sealed class UserRateLimitingHttpTests
    {
        private const string TooManyRequestsBody = "{\"message\":\"Too many requests. Please try again later.\"}";

        [Fact]
        public async Task Checkout_OverTheLimit_Returns429WithRetryAfterAndSkipsTheAction()
        {
            await using var host = await RateLimitHost.StartAsync();

            var allowed = new[] { await host.CheckoutAsync("user-a"), await host.CheckoutAsync("user-a") };
            using var rejected = await host.CheckoutAsync("user-a");

            Assert.All(allowed, response => Assert.Equal(HttpStatusCode.Conflict, response.StatusCode));
            await AssertTooManyRequestsAsync(rejected);
            host.Orchestrator.Verify(
                orchestrator => orchestrator.CheckoutAsync(
                    It.IsAny<Checkout>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
                Times.Exactly(2));
        }

        [Fact]
        public async Task Credential_IsSharedByChangePasswordAndUpdateProfile_AndSkipsTheAction()
        {
            await using var host = await RateLimitHost.StartAsync();

            using var changePassword = await host.ChangePasswordAsync("user-a");
            using var updateProfile = await host.UpdateProfileAsync("user-a");
            using var rejectedChange = await host.ChangePasswordAsync("user-a");
            using var rejectedProfile = await host.UpdateProfileAsync("user-a");

            Assert.Equal(HttpStatusCode.BadRequest, changePassword.StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, updateProfile.StatusCode);
            await AssertTooManyRequestsAsync(rejectedChange);
            await AssertTooManyRequestsAsync(rejectedProfile);
            host.Authentication.Verify(
                service => service.ChangePassword(
                    It.IsAny<ChangePassword>(), "user-a", It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
                Times.Once);
            host.Authentication.Verify(service => service.UpdateProfile("user-a", It.IsAny<UpdateProfile>()), Times.Once);
        }

        [Fact]
        public async Task Credential_IsSharedByTheEmailChangeRequest_AndSkipsTheAction()
        {
            await using var host = await RateLimitHost.StartAsync();

            using var changePassword = await host.ChangePasswordAsync("user-a");
            using var requestEmailChange = await host.RequestEmailChangeAsync("user-a");
            using var rejectedEmailChange = await host.RequestEmailChangeAsync("user-a");
            using var rejectedProfile = await host.UpdateProfileAsync("user-a");

            Assert.Equal(HttpStatusCode.BadRequest, changePassword.StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, requestEmailChange.StatusCode);
            await AssertTooManyRequestsAsync(rejectedEmailChange);
            await AssertTooManyRequestsAsync(rejectedProfile);
            host.EmailChange.Verify(
                service => service.RequestAsync("user-a", It.IsAny<RequestEmailChange>(), It.IsAny<CancellationToken>()),
                Times.Once);
            host.Authentication.Verify(service => service.UpdateProfile(It.IsAny<string>(), It.IsAny<UpdateProfile>()), Times.Never);
        }

        [Fact]
        public async Task Upload_OverTheLimit_Returns429BeforeTheActionRuns()
        {
            await using var host = await RateLimitHost.StartAsync();

            // Without a file the action answers 400, so a 429 proves it never ran.
            using var first = await host.UploadAsync("admin-a");
            using var second = await host.UploadAsync("admin-a");
            using var rejected = await host.UploadAsync("admin-a");

            Assert.Equal(HttpStatusCode.BadRequest, first.StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
            await AssertTooManyRequestsAsync(rejected);
        }

        [Fact]
        public async Task UsersBehindTheSameAddress_HaveIndependentBuckets()
        {
            await using var host = await RateLimitHost.StartAsync();
            await host.ExhaustCheckoutAsync("user-a");

            using var otherUser = await host.CheckoutAsync("user-b");
            using var sameUser = await host.CheckoutAsync("user-a");

            Assert.Equal(HttpStatusCode.Conflict, otherUser.StatusCode);
            Assert.Equal(HttpStatusCode.TooManyRequests, sameUser.StatusCode);
        }

        [Fact]
        public async Task OneUserIdInDifferentDemoWorkspaces_HasIndependentBuckets()
        {
            await using var host = await RateLimitHost.StartAsync();
            await host.ExhaustCheckoutAsync("user-a");

            using var demoA = await host.CheckoutAsync("user-a", demoSessionId: "demo-a");
            using var demoA2 = await host.CheckoutAsync("user-a", demoSessionId: "demo-a");
            using var demoAExhausted = await host.CheckoutAsync("user-a", demoSessionId: "demo-a");
            using var demoB = await host.CheckoutAsync("user-a", demoSessionId: "demo-b");
            using var normalStore = await host.CheckoutAsync("user-a");

            Assert.Equal(HttpStatusCode.Conflict, demoA.StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, demoA2.StatusCode);
            Assert.Equal(HttpStatusCode.TooManyRequests, demoAExhausted.StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, demoB.StatusCode);
            Assert.Equal(HttpStatusCode.TooManyRequests, normalStore.StatusCode);
        }

        [Fact]
        public async Task ExhaustingCredential_DoesNotExhaustCheckoutForTheSameUser()
        {
            await using var host = await RateLimitHost.StartAsync();
            (await host.ChangePasswordAsync("user-a")).Dispose();
            (await host.UpdateProfileAsync("user-a")).Dispose();
            using var credentialRejected = await host.ChangePasswordAsync("user-a");

            using var checkout = await host.CheckoutAsync("user-a");

            Assert.Equal(HttpStatusCode.TooManyRequests, credentialRejected.StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, checkout.StatusCode);
        }

        [Fact]
        public async Task Disabled_AllowsRequestsBeyondThePermitLimit()
        {
            await using var host = await RateLimitHost.StartAsync(enabled: false);

            for (var attempt = 0; attempt < 5; attempt++)
            {
                using var response = await host.CheckoutAsync("user-a");
                Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            }

            host.Orchestrator.Verify(
                orchestrator => orchestrator.CheckoutAsync(
                    It.IsAny<Checkout>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
                Times.Exactly(5));
        }

        [Fact]
        public async Task AnonymousRequests_AreRejectedByAuthorization_WithoutSpendingAUsersPermits()
        {
            await using var host = await RateLimitHost.StartAsync();

            for (var attempt = 0; attempt < 3; attempt++)
            {
                using var anonymous = await host.CheckoutAsync(userId: null);
                Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
            }

            using var signedIn = await host.CheckoutAsync("user-a");
            Assert.Equal(HttpStatusCode.Conflict, signedIn.StatusCode);
        }

        [Fact]
        public void Options_DefaultToTheApprovedPolicies()
        {
            var user = new ApiRuntimeOptions().RateLimiting.User;

            Assert.Equal((10, 60), (user.Checkout.PermitLimit, user.Checkout.WindowSeconds));
            Assert.Equal((5, 60), (user.Credential.PermitLimit, user.Credential.WindowSeconds));
            Assert.Equal((20, 60), (user.Upload.PermitLimit, user.Upload.WindowSeconds));
        }

        [Theory]
        [InlineData("Checkout:PermitLimit", "0", true)]
        [InlineData("Credential:WindowSeconds", "-1", true)]
        [InlineData("Upload:PermitLimit", "0", false)]
        public void Options_WithANonPositiveValue_FailValidation_EvenWhenDisabled(string setting, string value, bool enabled)
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Runtime:RateLimiting:Enabled"] = enabled.ToString(),
                    [$"Runtime:RateLimiting:User:{setting}"] = value,
                })
                .Build();
            var services = new ServiceCollection();
            services.AddOptions<ApiRuntimeOptions>().Bind(configuration.GetSection(ApiRuntimeOptions.SectionName));
            services.AddUserRateLimiting();
            using var provider = services.BuildServiceProvider();

            var exception = Assert.Throws<OptionsValidationException>(
                () => provider.GetRequiredService<IOptions<ApiRuntimeOptions>>().Value);
            var policy = setting.Split(':')[0];
            Assert.Contains(
                $"Runtime:RateLimiting:User:{policy} PermitLimit and WindowSeconds must be positive.",
                exception.Failures);
        }

        [Fact]
        public void PartitionKey_ComponentsCannotBeShiftedIntoAnotherBucket()
        {
            var a = new UserRateLimitPartitionKey(UserRateLimitPolicies.Checkout, "demo:x", true, "user");
            var b = new UserRateLimitPartitionKey(UserRateLimitPolicies.Checkout, "demo", true, "x:user");
            var address = new UserRateLimitPartitionKey(UserRateLimitPolicies.Checkout, string.Empty, false, "user");
            var user = new UserRateLimitPartitionKey(UserRateLimitPolicies.Checkout, string.Empty, true, "user");

            Assert.NotEqual(a, b);
            Assert.NotEqual(address, user);
            Assert.Equal(user, new UserRateLimitPartitionKey(UserRateLimitPolicies.Checkout, string.Empty, true, "user"));
        }

        private static async Task AssertTooManyRequestsAsync(HttpResponseMessage response)
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
            Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal(TooManyRequestsBody, await response.Content.ReadAsStringAsync());
            var retryAfter = Assert.Single(response.Headers.GetValues("Retry-After"));
            Assert.InRange(int.Parse(retryAfter, System.Globalization.CultureInfo.InvariantCulture), 1, 60);
        }

        private sealed class RateLimitHost : IAsyncDisposable
        {
            private readonly WebApplication _app;
            private readonly HttpClient _client;

            private RateLimitHost(
                WebApplication app,
                Mock<ICheckoutOrchestrator> orchestrator,
                Mock<AppAuthenticationService> authentication,
                Mock<IEmailChangeService> emailChange)
            {
                _app = app;
                _client = app.GetTestClient();
                Orchestrator = orchestrator;
                Authentication = authentication;
                EmailChange = emailChange;
            }

            public Mock<ICheckoutOrchestrator> Orchestrator { get; }

            public Mock<AppAuthenticationService> Authentication { get; }

            public Mock<IEmailChangeService> EmailChange { get; }

            public static async Task<RateLimitHost> StartAsync(bool enabled = true)
            {
                var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
                builder.WebHost.UseTestServer();
                builder.Logging.ClearProviders();
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Runtime:RateLimiting:Enabled"] = enabled.ToString(),
                    ["Runtime:RateLimiting:User:Checkout:PermitLimit"] = "2",
                    ["Runtime:RateLimiting:User:Credential:PermitLimit"] = "2",
                    ["Runtime:RateLimiting:User:Upload:PermitLimit"] = "2",
                });
                var orchestrator = new Mock<ICheckoutOrchestrator>();
                orchestrator
                    .Setup(service => service.CheckoutAsync(
                        It.IsAny<Checkout>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(CheckoutExecutionResult.InProgress());
                var authentication = new Mock<AppAuthenticationService>();
                authentication
                    .Setup(service => service.ChangePassword(
                        It.IsAny<ChangePassword>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new PasswordChangeResult(false, "Rejected by the test service."));
                authentication
                    .Setup(service => service.UpdateProfile(It.IsAny<string>(), It.IsAny<UpdateProfile>()))
                    .ReturnsAsync(new ServiceResponse(false, "Rejected by the test service."));
                var emailChange = new Mock<IEmailChangeService>();
                emailChange
                    .Setup(service => service.RequestAsync(It.IsAny<string>(), It.IsAny<RequestEmailChange>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new EmailChangeResult(EmailChangeOutcome.Invalid, "Rejected by the test service."));

                builder.Services.AddOptions<ApiRuntimeOptions>().Bind(builder.Configuration.GetSection(ApiRuntimeOptions.SectionName));
                builder.Services.AddUserRateLimiting();
                builder.Services.AddHttpContextAccessor();
                builder.Services.AddSingleton<IDemoRequestContext, HeaderDemoRequestContext>();
                builder.Services.AddSingleton(orchestrator.Object);
                builder.Services.AddSingleton(authentication.Object);
                builder.Services.AddSingleton(emailChange.Object);
                builder.Services.AddSingleton(Mock.Of<IOrderQueryService>());
                builder.Services.AddSingleton(Mock.Of<IShippingPolicyProvider>());
                builder.Services.AddSingleton(Mock.Of<IOrderTrackingService>());
                builder.Services.AddAuthentication(HeaderAuthenticationHandler.SchemeName)
                    .AddScheme<AuthenticationSchemeOptions, HeaderAuthenticationHandler>(HeaderAuthenticationHandler.SchemeName, null);
                builder.Services.AddAuthorization();
                builder.Services.AddControllers().AddApplicationPart(typeof(CartController).Assembly);

                var app = builder.Build();
                app.UseAuthentication();
                app.UseAuthorization();
                app.MapControllers();
                await app.StartAsync();
                return new RateLimitHost(app, orchestrator, authentication, emailChange);
            }

            public async Task ExhaustCheckoutAsync(string userId)
            {
                for (var attempt = 0; attempt < 2; attempt++)
                {
                    using var response = await CheckoutAsync(userId);
                    Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                }
            }

            public Task<HttpResponseMessage> CheckoutAsync(string? userId, string? demoSessionId = null)
            {
                var request = Request(HttpMethod.Post, "/api/cart/checkout", userId, "User", demoSessionId);
                request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
                request.Content = JsonContent.Create(new
                {
                    paymentMethodId = Guid.NewGuid(),
                    carts = new[] { new CartLineRequest(Guid.NewGuid(), null, 1) },
                });
                return _client.SendAsync(request);
            }

            public Task<HttpResponseMessage> ChangePasswordAsync(string userId)
            {
                var request = Request(HttpMethod.Post, "/api/authentication/change-password", userId, "User");
                request.Content = JsonContent.Create(new ChangePassword
                {
                    CurrentPassword = "Current123!",
                    NewPassword = "Changed123!",
                    ConfirmPassword = "Changed123!",
                });
                return _client.SendAsync(request);
            }

            public Task<HttpResponseMessage> UpdateProfileAsync(string userId)
            {
                var request = Request(HttpMethod.Post, "/api/authentication/update-profile", userId, "User");
                request.Content = JsonContent.Create(new UpdateProfile { FullName = "Rate Limited", Email = "user@example.com" });
                return _client.SendAsync(request);
            }

            public Task<HttpResponseMessage> RequestEmailChangeAsync(string userId)
            {
                var request = Request(HttpMethod.Post, "/api/authentication/change-email/request", userId, "User");
                request.Content = JsonContent.Create(new RequestEmailChange { NewEmail = "new@example.com", CurrentPassword = "Current123!" });
                return _client.SendAsync(request);
            }

            public Task<HttpResponseMessage> UploadAsync(string userId)
            {
                var request = Request(HttpMethod.Post, "/api/upload/image", userId, "Admin");
                request.Content = new MultipartFormDataContent { { new StringContent("no file"), "note" } };
                return _client.SendAsync(request);
            }

            public async ValueTask DisposeAsync()
            {
                _client.Dispose();
                await _app.DisposeAsync();
            }

            private static HttpRequestMessage Request(
                HttpMethod method,
                string path,
                string? userId,
                string role,
                string? demoSessionId = null)
            {
                var request = new HttpRequestMessage(method, path);
                if (userId is not null)
                {
                    request.Headers.Add(HeaderAuthenticationHandler.UserHeader, userId);
                    request.Headers.Add(HeaderAuthenticationHandler.RoleHeader, role);
                }

                if (demoSessionId is not null)
                {
                    request.Headers.Add(HeaderDemoRequestContext.Header, demoSessionId);
                }

                return request;
            }
        }

        private sealed class HeaderAuthenticationHandler(
            IOptionsMonitor<AuthenticationSchemeOptions> options,
            ILoggerFactory logger,
            UrlEncoder encoder)
            : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
        {
            public const string SchemeName = "RateLimitTest";
            public const string UserHeader = "X-Test-User";
            public const string RoleHeader = "X-Test-Role";

            protected override Task<AuthenticateResult> HandleAuthenticateAsync()
            {
                var userId = Request.Headers[UserHeader].ToString();
                if (string.IsNullOrEmpty(userId))
                {
                    return Task.FromResult(AuthenticateResult.NoResult());
                }

                var identity = new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.NameIdentifier, userId),
                        new Claim(ClaimTypes.Role, Request.Headers[RoleHeader].ToString()),
                    ],
                    SchemeName);
                return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
            }
        }

        private sealed class HeaderDemoRequestContext(IHttpContextAccessor accessor) : IDemoRequestContext
        {
            public const string Header = "X-Test-Demo";

            public bool IsDemo => !string.IsNullOrEmpty(SessionId);

            public string? SessionId
            {
                get
                {
                    var value = accessor.HttpContext?.Request.Headers[Header].ToString();
                    return string.IsNullOrEmpty(value) ? null : value;
                }
            }

            public void EndAfterRequest()
            {
            }
        }
    }
}
