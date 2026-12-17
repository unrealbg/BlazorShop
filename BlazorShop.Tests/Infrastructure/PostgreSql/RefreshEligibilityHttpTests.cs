namespace BlazorShop.Tests.Infrastructure.PostgreSql
{
    using System.Net;
    using System.Net.Http.Headers;
    using System.Net.Http.Json;
    using System.Data.Common;
    using System.Security.Cryptography;
    using System.Text.Json;
    using System.Threading.RateLimiting;

    using BlazorShop.API.Controllers;
    using BlazorShop.API.Demo;
    using BlazorShop.API.Options;
    using BlazorShop.API.SessionObservation;
    using BlazorShop.Application;
    using BlazorShop.Application.DTOs;
    using BlazorShop.Application.DTOs.Admin.Users;
    using BlazorShop.Application.DTOs.UserIdentity;
    using BlazorShop.Application.Options;
    using BlazorShop.Domain.Entities.Identity;
    using BlazorShop.Infrastructure;
    using BlazorShop.Infrastructure.Data;

    using Microsoft.AspNetCore.Builder;
    using Microsoft.AspNetCore.Hosting;
    using Microsoft.AspNetCore.Identity;
    using Microsoft.AspNetCore.TestHost;
    using Microsoft.EntityFrameworkCore;
    using Microsoft.EntityFrameworkCore.Diagnostics;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;

    using Xunit;

    [Collection(PostgreSqlCollection.Name)]
    public sealed class RefreshEligibilityHttpTests(PostgreSqlFixture database)
    {
        [Theory]
        [InlineData("User")]
        [InlineData("Admin")]
        public async Task AdminLock_RejectsExistingRefreshCookieAndClearsIt(string role)
        {
            await using var host = await IdentityHttpHost.CreateAsync(database.ConnectionString);
            var customer = await host.CreateUserAsync(role);
            var admin = await host.CreateUserAsync("Admin");
            var session = await host.LoginAsync(customer);
            var administrator = await host.LoginAsync(admin);

            using var locked = await host.AdminAsync(administrator, customer.Id, "lock", new UserLockRequestDto());
            Assert.Equal(HttpStatusCode.OK, locked.StatusCode);
            using var response = await host.RefreshAsync(session);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            await AssertRejectedAsync(response);
            await host.AssertAllRevokedAsync(customer);
            Assert.Equal(1, await host.TokenCountAsync(customer));
        }

        [Fact]
        public async Task AdminLock_RevokesEverySessionFamily_UnlockRequiresNewLogin()
        {
            await using var host = await IdentityHttpHost.CreateAsync(database.ConnectionString);
            var customer = await host.CreateUserAsync("User");
            var administrator = await host.LoginAsync(await host.CreateUserAsync("Admin"));
            var original = await host.LoginAsync(customer);
            var replacement = await host.RotateAsync(original);
            var secondBrowser = await host.LoginAsync(customer);
            var otherUser = await host.LoginAsync(await host.CreateUserAsync("User"));

            using var locked = await host.AdminAsync(administrator, customer.Id, "lock", new UserLockRequestDto());
            Assert.Equal(HttpStatusCode.OK, locked.StatusCode);
            await host.AssertAllRevokedAsync(customer);
            using var unlocked = await host.AdminAsync(administrator, customer.Id, "unlock");
            Assert.Equal(HttpStatusCode.OK, unlocked.StatusCode);
            foreach (var session in new[] { original, replacement, secondBrowser })
            {
                using var response = await host.RefreshAsync(session);
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                await AssertRejectedAsync(response);
            }

            await host.RotateAsync(otherUser);
            await host.RotateAsync(await host.LoginAsync(customer));
        }

        [Fact]
        public async Task Deactivate_RevokesSessionsAndDeniesLoginAndRefresh()
        {
            await using var host = await IdentityHttpHost.CreateAsync(database.ConnectionString);
            var customer = await host.CreateUserAsync("User");
            var session = await host.LoginAsync(customer);
            var administrator = await host.LoginAsync(await host.CreateUserAsync("Admin"));
            using var deactivated = await host.SendAsync(HttpMethod.Delete, $"/api/admin/users/{customer.Id}", administrator);
            Assert.Equal(HttpStatusCode.OK, deactivated.StatusCode);
            await host.AssertAllRevokedAsync(customer);
            using var response = await host.RefreshAsync(session);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            await AssertRejectedAsync(response);
            await host.AssertLoginDeniedAsync(customer);
        }

        [Fact]
        public async Task IdentityPasswordLockout_DeniesRefreshAndRevokesThePresentedFamily()
        {
            await using var host = await IdentityHttpHost.CreateAsync(database.ConnectionString);
            var customer = await host.CreateUserAsync("User");
            var original = await host.LoginAsync(customer);
            var current = await host.RotateAsync(original);
            for (var attempt = 0; attempt < 5; attempt++) await host.AssertLoginDeniedAsync(customer, "Incorrect-password-123!");
            using var response = await host.RefreshAsync(current);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            await AssertRejectedAsync(response);
            await host.AssertAllRevokedAsync(customer);
            Assert.Equal(2, await host.TokenCountAsync(customer));
        }

        [Theory]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(true, true)]
        public async Task RequiredConfirmation_AppliesToRefresh_ConfirmationDoesNotResurrectToken(bool requireAccount, bool requireEmail)
        {
            await using var host = await IdentityHttpHost.CreateAsync(database.ConnectionString, requireAccount: requireAccount, requireEmail: requireEmail);
            var customer = await host.CreateUserAsync("User");
            var session = await host.LoginAsync(customer);
            await host.SetConfirmationAsync(customer, false);
            using var response = await host.RefreshAsync(session);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            await AssertRejectedAsync(response);
            await host.AssertAllRevokedAsync(customer);
            var administrator = await host.LoginAsync(await host.CreateUserAsync("Admin"));
            using var confirmed = await host.AdminAsync(administrator, customer.Id, "confirm-email");
            Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
            using var stale = await host.RefreshAsync(session);
            Assert.Equal(HttpStatusCode.BadRequest, stale.StatusCode);
            await host.RotateAsync(await host.LoginAsync(customer));
        }

        [Fact]
        public async Task ConfirmationDisabled_UnconfirmedAccountCanLoginAndRefresh()
        {
            await using var host = await IdentityHttpHost.CreateAsync(database.ConnectionString, requireAccount: false, requireEmail: false);
            var customer = await host.CreateUserAsync("User", confirmed: false);
            await host.RotateAsync(await host.LoginAsync(customer));
        }

        [Theory]
        [InlineData("User", HttpStatusCode.Forbidden)]
        [InlineData("Admin", HttpStatusCode.OK)]
        public async Task NormalLoginAndRefresh_PreserveRolesAndLogout(string role, HttpStatusCode adminStatus)
        {
            await using var host = await IdentityHttpHost.CreateAsync(database.ConnectionString);
            var user = await host.CreateUserAsync(role);
            var session = await host.RotateAsync(await host.LoginAsync(user));
            using var customerResponse = await host.SendAsync(HttpMethod.Get, "/test/customer", session);
            Assert.Equal(HttpStatusCode.NoContent, customerResponse.StatusCode);
            using var adminResponse = await host.SendAsync(HttpMethod.Get, "/api/admin/users/roles", session);
            Assert.Equal(adminStatus, adminResponse.StatusCode);
            using var logout = await host.SendAsync(HttpMethod.Post, "/api/authentication/logout", session, useCookie: true);
            Assert.Equal(HttpStatusCode.OK, logout.StatusCode);
            using var repeatedLogout = await host.SendAsync(HttpMethod.Post, "/api/authentication/logout", session, useCookie: true);
            Assert.Equal(HttpStatusCode.OK, repeatedLogout.StatusCode);
            using var stale = await host.RefreshAsync(session);
            Assert.Equal(HttpStatusCode.BadRequest, stale.StatusCode);
            await AssertRejectedAsync(stale);
        }

        [Fact]
        public async Task RotatedCookieReplay_RevokesDescendantsButNotIndependentSession()
        {
            await using var host = await IdentityHttpHost.CreateAsync(database.ConnectionString);
            var user = await host.CreateUserAsync("User");
            var original = await host.LoginAsync(user);
            var replacement = await host.RotateAsync(original);
            var independent = await host.LoginAsync(user);
            using var replay = await host.RefreshAsync(original);
            Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);
            await AssertRejectedAsync(replay);
            using var descendant = await host.RefreshAsync(replacement);
            Assert.Equal(HttpStatusCode.BadRequest, descendant.StatusCode);
            await host.RotateAsync(independent);
        }

        [Fact]
        public async Task LockDoesNotIntroduceImmediateAccessJwtRevocation()
        {
            await using var host = await IdentityHttpHost.CreateAsync(database.ConnectionString);
            var user = await host.CreateUserAsync("User");
            var session = await host.LoginAsync(user);
            var admin = await host.LoginAsync(await host.CreateUserAsync("Admin"));
            using var locked = await host.AdminAsync(admin, user.Id, "lock", new UserLockRequestDto());
            Assert.Equal(HttpStatusCode.OK, locked.StatusCode);
            using var existingAccess = await host.SendAsync(HttpMethod.Get, "/test/customer", session);
            Assert.Equal(HttpStatusCode.NoContent, existingAccess.StatusCode);
            using var denied = await host.RefreshAsync(session);
            Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
        }

        [Fact]
        public async Task PasswordChange_ContinuesCallerFamily_RevokesOtherFamilies_RefreshUsesCurrentRole()
        {
            // Owner-approved policy (WP2a): a password change ends every other session; only the
            // caller's presented family continues, rotated and bound to the new account stamp.
            await using var host = await IdentityHttpHost.CreateAsync(database.ConnectionString);
            var user = await host.CreateUserAsync("User");
            var session = await host.LoginAsync(user);
            var otherFamily = await host.LoginAsync(user);
            var admin = await host.LoginAsync(await host.CreateUserAsync("Admin"));
            using var password = await host.ChangePasswordAsync(session, presentCookie: true);
            Assert.Equal(HttpStatusCode.OK, password.StatusCode);
            session = await IdentityHttpHost.ReadPasswordChangeSessionAsync(password);
            using var otherRefresh = await host.RefreshAsync(otherFamily);
            Assert.Equal(HttpStatusCode.BadRequest, otherRefresh.StatusCode);
            session = await host.RotateAsync(session);
            using var roles = await host.SendAsync(HttpMethod.Put, $"/api/admin/users/{user.Id}/roles", admin,
                new UpdateUserRolesDto { Roles = ["Admin"] });
            Assert.Equal(HttpStatusCode.OK, roles.StatusCode);
            using var oldRole = await host.SendAsync(HttpMethod.Get, "/api/admin/users/roles", session);
            Assert.Equal(HttpStatusCode.Forbidden, oldRole.StatusCode);
            var current = await host.RotateAsync(session);
            using var newRole = await host.SendAsync(HttpMethod.Get, "/api/admin/users/roles", current);
            Assert.Equal(HttpStatusCode.OK, newRole.StatusCode);
        }

        [Fact]
        public async Task PasswordChange_WithCookie_RevokesStampedAndLegacyFamilies_RotatesCallerPreservingFamilyStart()
        {
            await using var host = await IdentityHttpHost.CreateAsync(database.ConnectionString);
            var user = await host.CreateUserAsync("User");
            var caller = await host.LoginAsync(user);
            var stamped = await host.LoginAsync(user);
            var legacy = await host.LoginAsync(user);
            await host.ClearStampHashAsync(legacy);
            var familyStart = DateTime.UtcNow.AddDays(-3);
            await host.SetFamilyCreatedAtAsync(caller, familyStart);
            var previousCaller = await host.TokenAsync(caller);

            using var response = await host.ChangePasswordAsync(caller, presentCookie: true);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var continued = await IdentityHttpHost.ReadPasswordChangeSessionAsync(response);

            var successor = await host.TokenAsync(continued);
            Assert.Null(successor.RevokedAtUtc);
            Assert.Equal((await host.TokenAsync(caller)).FamilyCreatedAtUtc, successor.FamilyCreatedAtUtc);
            Assert.Equal(previousCaller.FamilyCreatedAtUtc, successor.FamilyCreatedAtUtc);
            Assert.Equal(await host.CurrentStampHashAsync(user), successor.SecurityStampHash);
            Assert.NotEqual(previousCaller.SecurityStampHash, successor.SecurityStampHash);
            var rotatedCaller = await host.TokenAsync(caller);
            Assert.NotNull(rotatedCaller.RevokedAtUtc);
            Assert.Equal(successor.TokenHash, rotatedCaller.ReplacedByTokenHash);
            Assert.NotNull((await host.TokenAsync(stamped)).RevokedAtUtc);
            Assert.NotNull((await host.TokenAsync(legacy)).RevokedAtUtc);
            Assert.Equal(1, await host.ActiveTokenCountAsync(user));

            using var access = await host.SendAsync(HttpMethod.Get, "/test/customer", continued);
            Assert.Equal(HttpStatusCode.NoContent, access.StatusCode);
            using var stampedRefresh = await host.RefreshAsync(stamped);
            Assert.Equal(HttpStatusCode.BadRequest, stampedRefresh.StatusCode);
            using var legacyRefresh = await host.RefreshAsync(legacy);
            Assert.Equal(HttpStatusCode.BadRequest, legacyRefresh.StatusCode);
            continued = await host.RotateAsync(continued);
            // Replaying the pre-change cookie is reuse of a rotated credential and stays rejected.
            using var replay = await host.RefreshAsync(caller);
            Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);
            await AssertRejectedAsync(replay);
        }

        [Fact]
        public async Task PasswordChange_WithoutCookie_RevokesEveryFamily_AndIssuesNoCookie()
        {
            await using var host = await IdentityHttpHost.CreateAsync(database.ConnectionString);
            var user = await host.CreateUserAsync("User");
            var first = await host.LoginAsync(user);
            var second = await host.LoginAsync(user);
            await host.ClearStampHashAsync(second);

            using var response = await host.ChangePasswordAsync(first, presentCookie: false);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using (var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()))
            {
                Assert.True(body.RootElement.GetProperty("success").GetBoolean());
                Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("payload").ValueKind);
            }

            Assert.False(response.Headers.Contains("Set-Cookie"));
            await host.AssertAllRevokedAsync(user);
            Assert.Equal(2, await host.TokenCountAsync(user));
            using var firstRefresh = await host.RefreshAsync(first);
            Assert.Equal(HttpStatusCode.BadRequest, firstRefresh.StatusCode);
            using var secondRefresh = await host.RefreshAsync(second);
            Assert.Equal(HttpStatusCode.BadRequest, secondRefresh.StatusCode);
            await host.AssertLoginDeniedAsync(user);
            Assert.NotNull(await host.LoginAsync(user, password: IdentityHttpHost.ChangedPassword));
        }

        [Fact]
        public async Task PasswordChange_WithAnotherAccountsCookie_RevokesCallerFamilies_ClearsCookie_LeavesOtherAccount()
        {
            await using var host = await IdentityHttpHost.CreateAsync(database.ConnectionString);
            var user = await host.CreateUserAsync("User");
            var other = await host.CreateUserAsync("User");
            var session = await host.LoginAsync(user);
            var otherSession = await host.LoginAsync(other);

            using var response = await host.ChangePasswordAsync(session, presentCookie: false, cookieOverride: otherSession.Cookie);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.TryGetValues("Set-Cookie", out var cookies));
            Assert.Contains(cookies, cookie => cookie.StartsWith("__Host-blazorshop-refresh=;", StringComparison.Ordinal));
            Assert.DoesNotContain(cookies, cookie => cookie.StartsWith("__Host-blazorshop-refresh=", StringComparison.Ordinal)
                && !cookie.StartsWith("__Host-blazorshop-refresh=;", StringComparison.Ordinal));

            await host.AssertAllRevokedAsync(user);
            Assert.Null((await host.TokenAsync(otherSession)).RevokedAtUtc);
            Assert.NotNull(await host.RotateAsync(otherSession));
        }

        [Fact]
        public async Task LegacyUnboundToken_IsBoundOnFirstRotation_ThenRejectedAfterStampChange()
        {
            await using var host = await IdentityHttpHost.CreateAsync(database.ConnectionString);
            var user = await host.CreateUserAsync("User");
            var legacy = await host.LoginAsync(user);
            await host.ClearStampHashAsync(legacy);
            var independent = await host.LoginAsync(user);

            var bound = await host.RotateAsync(legacy);
            var boundToken = await host.TokenAsync(bound);
            Assert.Equal(await host.CurrentStampHashAsync(user), boundToken.SecurityStampHash);
            Assert.Equal((await host.TokenAsync(legacy)).FamilyCreatedAtUtc, boundToken.FamilyCreatedAtUtc);

            await host.RotateSecurityStampAsync(user);
            using var rejected = await host.RefreshAsync(bound);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            await AssertRejectedAsync(rejected);
            var rejectedToken = await host.TokenAsync(bound);
            Assert.NotNull(rejectedToken.RevokedAtUtc);
            Assert.Null(rejectedToken.ReplacedByTokenHash);
            using var independentRefresh = await host.RefreshAsync(independent);
            Assert.Equal(HttpStatusCode.BadRequest, independentRefresh.StatusCode);
        }

        [Fact]
        public async Task FamilyAbsoluteLifetime_ClampsSlidingExpiryOnLoginAndRotation()
        {
            await using var host = await IdentityHttpHost.CreateAsync(database.ConnectionString);
            var user = await host.CreateUserAsync("User");
            var session = await host.LoginAsync(user);
            var issued = await host.TokenAsync(session);
            Assert.Equal(issued.CreatedAtUtc, issued.FamilyCreatedAtUtc);
            Assert.Equal(issued.CreatedAtUtc.AddDays(14), issued.ExpiresAtUtc);
            Assert.Equal(await host.CurrentStampHashAsync(user), issued.SecurityStampHash);

            var familyStart = DateTime.UtcNow.AddDays(-20);
            await host.SetFamilyCreatedAtAsync(session, familyStart);
            var familyStartStored = (await host.TokenAsync(session)).FamilyCreatedAtUtc;
            var rotated = await host.TokenAsync(await host.RotateAsync(session));

            Assert.Equal(familyStartStored, rotated.FamilyCreatedAtUtc);
            Assert.Equal(familyStartStored.AddDays(30), rotated.ExpiresAtUtc);
            Assert.True(rotated.ExpiresAtUtc < rotated.CreatedAtUtc.AddDays(14));
        }

        [Fact]
        public async Task ExpiredFamily_RotationFailsCleanly_WithoutReuseRevocationOfOtherFamilies()
        {
            await using var host = await IdentityHttpHost.CreateAsync(database.ConnectionString);
            var user = await host.CreateUserAsync("User");
            var exhausted = await host.LoginAsync(user);
            var other = await host.LoginAsync(user);
            await host.SetFamilyCreatedAtAsync(exhausted, DateTime.UtcNow.AddDays(-31));

            using var rejected = await host.RefreshAsync(exhausted);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            await AssertRejectedAsync(rejected);
            var exhaustedToken = await host.TokenAsync(exhausted);
            Assert.NotNull(exhaustedToken.RevokedAtUtc);
            Assert.Null(exhaustedToken.ReplacedByTokenHash);
            Assert.Null((await host.TokenAsync(other)).RevokedAtUtc);
            Assert.NotNull(await host.RotateAsync(other));
        }

        [Fact]
        public async Task LockBetweenEligibilityAndInsert_CannotIssueReplacement()
        {
            var barrier = new IssuanceBarrier();
            await using var host = await IdentityHttpHost.CreateAsync(database.ConnectionString, barrier);
            var user = await host.CreateUserAsync("User");
            var session = await host.LoginAsync(user);
            var admin = await host.LoginAsync(await host.CreateUserAsync("Admin"));
            barrier.Arm();
            var refresh = host.RefreshAsync(session);
            try
            {
                await barrier.Reached.Task.WaitAsync(TimeSpan.FromSeconds(30));
                using var locked = await host.AdminAsync(admin, user.Id, "lock", new UserLockRequestDto());
                Assert.Equal(HttpStatusCode.OK, locked.StatusCode);
            }
            finally { barrier.Release.TrySetResult(); }
            using var response = await refresh;
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            await AssertRejectedAsync(response);
            Assert.Equal(1, await host.TokenCountAsync(user));
            await host.AssertAllRevokedAsync(user);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task IssuanceAlreadyHoldingUserLock_CompletesBeforeAdminRevokesItsReplacement(bool deactivate)
        {
            var barrier = new IssuanceBarrier(pauseAfterLock: true);
            await using var host = await IdentityHttpHost.CreateAsync(database.ConnectionString, barrier);
            var user = await host.CreateUserAsync("User");
            var session = await host.LoginAsync(user);
            var admin = await host.LoginAsync(await host.CreateUserAsync("Admin"));
            barrier.Arm();
            var refresh = host.RotateAsync(session);
            Task<HttpResponseMessage>? locking = null;
            try
            {
                await barrier.Reached.Task.WaitAsync(TimeSpan.FromSeconds(30));
                locking = deactivate
                    ? host.SendAsync(HttpMethod.Delete, $"/api/admin/users/{user.Id}", admin)
                    : host.AdminAsync(admin, user.Id, "lock", new UserLockRequestDto());
                await barrier.AccountWriteStarted.Task.WaitAsync(TimeSpan.FromSeconds(30));
            }
            finally { barrier.Release.TrySetResult(); }

            var replacement = await refresh;
            using var locked = await locking!;
            Assert.Equal(HttpStatusCode.OK, locked.StatusCode);
            await host.AssertAllRevokedAsync(user);
            using var denied = await host.RefreshAsync(replacement);
            Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
            await AssertRejectedAsync(denied);
        }

        private sealed class IssuanceBarrier(bool pauseAfterLock = false) : DbCommandInterceptor
        {
            private int armed;
            private DbCommand? issuanceCommand;
            public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public TaskCompletionSource AccountWriteStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public void Arm() => Interlocked.Exchange(ref armed, 1);

            public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
                CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
            {
                if (command.CommandText.Contains("FOR UPDATE", StringComparison.Ordinal) && Interlocked.Exchange(ref armed, 0) == 1)
                {
                    issuanceCommand = command;
                    if (!pauseAfterLock) await PauseAsync(cancellationToken);
                }

                if (issuanceCommand is not null && command.CommandText.Contains("UPDATE \"AspNetUsers\"", StringComparison.Ordinal))
                    AccountWriteStarted.TrySetResult();

                return result;
            }

            public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
                DbDataReader result, CancellationToken cancellationToken = default)
            {
                if (pauseAfterLock && ReferenceEquals(issuanceCommand, command)) await PauseAsync(cancellationToken);
                return result;
            }

            private async Task PauseAsync(CancellationToken cancellationToken)
            {
                Reached.TrySetResult();
                await Release.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            }
        }

        internal static async Task AssertRejectedAsync(HttpResponseMessage response)
        {
            var result = await response.Content.ReadFromJsonAsync<LoginResponse>();
            Assert.NotNull(result);
            Assert.False(result.Success);
            Assert.True(string.IsNullOrEmpty(result.Token));
            Assert.True(string.IsNullOrEmpty(result.RefreshToken));
            Assert.True(response.Headers.TryGetValues("Set-Cookie", out var cookies));
            Assert.Contains(cookies, cookie => cookie.StartsWith("__Host-blazorshop-refresh=;", StringComparison.Ordinal)
                && cookie.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase));
        }

        internal sealed record TestUser(string Id, string Email);
        internal sealed record Session(string AccessToken, string Cookie);

        // Real application services, Identity stores, bearer validation and controllers.
        // TestServer replaces the socket; PostgreSQL is a disposable Testcontainers database.
        internal sealed class IdentityHttpHost(WebApplication app, HttpClient client) : IAsyncDisposable
        {
            public const string Password = "Isolated-test-password-123!";
            public const string ChangedPassword = "Changed-isolated-password-456!";
            public IServiceProvider Services => app.Services;

            public static async Task<IdentityHttpHost> CreateAsync(string connectionString, IInterceptor? interceptor = null,
                bool requireAccount = true, bool requireEmail = true, string? observationKey = null, bool demoEnabled = false,
                Action<IServiceCollection>? configureServices = null)
            {
                var builder = WebApplication.CreateBuilder(new WebApplicationOptions
                {
                    EnvironmentName = "Development",
                    ContentRootPath = AppContext.BaseDirectory,
                });
                builder.WebHost.UseTestServer();
                builder.Logging.ClearProviders();
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:DefaultConnection"] = connectionString,
                    ["JWT:Key"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)),
                    ["JWT:Issuer"] = "isolated-identity-tests",
                    ["JWT:Audience"] = "isolated-identity-tests",
                    ["ClientApp:BaseUrl"] = "https://localhost",
                    ["Commerce:Currency"] = "EUR",
                    ["Identity:RequireConfirmedAccount"] = requireAccount.ToString(),
                    ["Identity:RequireConfirmedEmail"] = requireEmail.ToString(),
                    ["EmailSettings:Enabled"] = "false",
                    ["Demo:Enabled"] = demoEnabled.ToString(),
                    ["Demo:Password"] = Password,
                    ["SessionObservation:Enabled"] = (observationKey is not null).ToString(),
                    ["SessionObservation:ServiceKey"] = observationKey,
                    ["Stripe:Enabled"] = "false",
                });
                builder.Services.AddApplication(builder.Configuration);
                builder.Services.AddInfrastructure(builder.Configuration);
                builder.Services.AddOptions<SessionObservationOptions>()
                    .Bind(builder.Configuration.GetSection(SessionObservationOptions.SectionName));
                if (interceptor is not null) builder.Services.AddDbContext<AppDbContext>(options => options.AddInterceptors(interceptor));
                builder.Services.AddOptions<IdentityConfirmationOptions>()
                    .Bind(builder.Configuration.GetSection(IdentityConfirmationOptions.SectionName));
                builder.Services.Configure<IdentityOptions>(options =>
                {
                    options.SignIn.RequireConfirmedAccount = requireAccount;
                    options.SignIn.RequireConfirmedEmail = requireEmail;
                });
                builder.Services.Configure<ApiRuntimeOptions>(_ => { });
                builder.Services.AddAuthorization();
                builder.Services.AddControllers().AddApplicationPart(typeof(AuthenticationController).Assembly);
                builder.Services.AddRateLimiter(options => options.AddPolicy("AuthApi",
                    _ => RateLimitPartition.GetNoLimiter("isolated-test")));
                configureServices?.Invoke(builder.Services);
                var app = builder.Build();
                app.UseMiddleware<SessionObservationGate>();
                app.UseMiddleware<DemoSessionMiddleware>();
                app.UseAuthentication();
                app.UseAuthorization();
                app.UseRateLimiter();
                app.MapControllers();
                app.MapGet("/test/customer", () => Microsoft.AspNetCore.Http.Results.NoContent())
                    .RequireAuthorization(policy => policy.RequireRole("User", "Admin"));
                await app.StartAsync();
                var client = app.GetTestClient();
                client.BaseAddress = new Uri("https://localhost");
                return new IdentityHttpHost(app, client);
            }

            public async Task<TestUser> CreateUserAsync(string role, bool confirmed = true)
            {
                await using var scope = app.Services.CreateAsyncScope();
                var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
                if (!await roles.RoleExistsAsync(role))
                {
                    Assert.True((await roles.CreateAsync(new IdentityRole(role))).Succeeded);
                }

                var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
                var email = $"identity-{Guid.NewGuid():N}@example.test";
                var user = new AppUser { UserName = email, Email = email, EmailConfirmed = confirmed, FullName = "Isolated User" };
                Assert.True((await users.CreateAsync(user, Password)).Succeeded);
                Assert.True((await users.AddToRoleAsync(user, role)).Succeeded);
                return new TestUser(user.Id, email);
            }

            public async Task<Session> LoginAsync(TestUser user, string? demoCredential = null, string password = Password)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/api/authentication/login")
                {
                    Content = JsonContent.Create(new LoginUser { Email = user.Email, Password = password }),
                };
                if (demoCredential is not null) request.Headers.Add("X-BlazorShop-Demo-Session", demoCredential);
                using var response = await client.SendAsync(request);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                return await ReadSessionAsync(response);
            }

            public async Task<Session> RotateAsync(Session session)
            {
                using var response = await RefreshAsync(session);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                return await ReadSessionAsync(response);
            }

            internal static async Task<Session> ReadSessionAsync(HttpResponseMessage response)
            {
                var result = await response.Content.ReadFromJsonAsync<LoginResponse>();
                Assert.NotNull(result);
                Assert.True(result.Success);
                Assert.True(!string.IsNullOrWhiteSpace(result.Token));
                Assert.True(string.IsNullOrEmpty(result.RefreshToken));
                var cookie = response.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith("__Host-blazorshop-refresh=", StringComparison.Ordinal));
                return new Session(result.Token, cookie.Split(';')[0]);
            }

            public async Task AssertLoginDeniedAsync(TestUser user, string password = Password)
            {
                using var response = await client.PostAsJsonAsync("/api/authentication/login", new LoginUser { Email = user.Email, Password = password });
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                var result = await response.Content.ReadFromJsonAsync<LoginResponse>();
                Assert.NotNull(result);
                Assert.False(result.Success);
                Assert.True(string.IsNullOrEmpty(result.Token));
                Assert.False(response.Headers.Contains("Set-Cookie"));
            }

            public async Task SetConfirmationAsync(TestUser user, bool confirmed)
            {
                await using var scope = app.Services.CreateAsyncScope();
                var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
                var stored = await users.FindByIdAsync(user.Id);
                Assert.NotNull(stored);
                stored.EmailConfirmed = confirmed;
                Assert.True((await users.UpdateAsync(stored)).Succeeded);
            }

            public async Task<int> TokenCountAsync(TestUser user)
            {
                await using var scope = app.Services.CreateAsyncScope();
                return await scope.ServiceProvider.GetRequiredService<AppDbContext>().RefreshTokens.CountAsync(token => token.UserId == user.Id);
            }

            public async Task AssertAllRevokedAsync(TestUser user)
            {
                await using var scope = app.Services.CreateAsyncScope();
                var tokens = await scope.ServiceProvider.GetRequiredService<AppDbContext>().RefreshTokens
                    .AsNoTracking().Where(token => token.UserId == user.Id).ToListAsync();
                Assert.NotEmpty(tokens);
                Assert.All(tokens, token => Assert.NotNull(token.RevokedAtUtc));
            }

            public async Task<HttpResponseMessage> ChangePasswordAsync(Session session, bool presentCookie, string? cookieOverride = null)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/api/authentication/change-password")
                {
                    Content = JsonContent.Create(new ChangePassword
                    {
                        CurrentPassword = Password,
                        NewPassword = ChangedPassword,
                        ConfirmPassword = ChangedPassword,
                    }),
                };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
                var cookie = cookieOverride ?? (presentCookie ? session.Cookie : null);
                if (cookie is not null) request.Headers.Add("Cookie", cookie);
                return await client.SendAsync(request);
            }

            internal static async Task<Session> ReadPasswordChangeSessionAsync(HttpResponseMessage response)
            {
                using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                Assert.True(body.RootElement.GetProperty("success").GetBoolean());
                var token = body.RootElement.GetProperty("payload").GetProperty("token").GetString();
                Assert.False(string.IsNullOrWhiteSpace(token));
                Assert.False(body.RootElement.TryGetProperty("refreshToken", out _));
                var cookie = response.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith("__Host-blazorshop-refresh=", StringComparison.Ordinal));
                return new Session(token!, cookie.Split(';')[0]);
            }

            public async Task<RefreshToken> TokenAsync(Session session)
            {
                var hash = CookieTokenHash(session);
                await using var scope = app.Services.CreateAsyncScope();
                var token = await scope.ServiceProvider.GetRequiredService<AppDbContext>().RefreshTokens
                    .AsNoTracking().SingleOrDefaultAsync(item => item.TokenHash == hash);
                Assert.NotNull(token);
                return token;
            }

            public async Task SetFamilyCreatedAtAsync(Session session, DateTime familyCreatedAtUtc)
            {
                var hash = CookieTokenHash(session);
                await using var scope = app.Services.CreateAsyncScope();
                Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<AppDbContext>().RefreshTokens
                    .Where(item => item.TokenHash == hash)
                    .ExecuteUpdateAsync(update => update.SetProperty(item => item.FamilyCreatedAtUtc, familyCreatedAtUtc)));
            }

            // Simulates a token issued before stamp binding existed (migrated rows are NULL).
            public async Task ClearStampHashAsync(Session session)
            {
                var hash = CookieTokenHash(session);
                await using var scope = app.Services.CreateAsyncScope();
                Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<AppDbContext>().RefreshTokens
                    .Where(item => item.TokenHash == hash)
                    .ExecuteUpdateAsync(update => update.SetProperty(item => item.SecurityStampHash, (string?)null)));
            }

            public async Task RotateSecurityStampAsync(TestUser user)
            {
                await using var scope = app.Services.CreateAsyncScope();
                var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
                var stored = await users.FindByIdAsync(user.Id);
                Assert.NotNull(stored);
                Assert.True((await users.UpdateSecurityStampAsync(stored)).Succeeded);
            }

            public async Task<string> CurrentStampHashAsync(TestUser user)
            {
                await using var scope = app.Services.CreateAsyncScope();
                var stamp = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Users.AsNoTracking()
                    .Where(item => item.Id == user.Id).Select(item => item.SecurityStamp).SingleAsync();
                return Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(stamp ?? string.Empty)));
            }

            public async Task<int> ActiveTokenCountAsync(TestUser user)
            {
                await using var scope = app.Services.CreateAsyncScope();
                return await scope.ServiceProvider.GetRequiredService<AppDbContext>().RefreshTokens
                    .CountAsync(token => token.UserId == user.Id && token.RevokedAtUtc == null);
            }

            // The cookie carries the escaped raw credential; the store keeps only its SHA-256.
            private static string CookieTokenHash(Session session)
            {
                var raw = Uri.UnescapeDataString(session.Cookie[(session.Cookie.IndexOf('=') + 1)..]);
                return Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(raw)));
            }

            public Task<HttpResponseMessage> RefreshAsync(Session session) => SendAsync(HttpMethod.Post, "/api/authentication/refresh-token", session, useCookie: true);

            public Task<HttpResponseMessage> AdminAsync(Session admin, string id, string action, UserLockRequestDto? request = null) =>
                SendAsync(HttpMethod.Post, $"/api/admin/users/{id}/{action}", admin, request);

            public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, Session session, object? body = null, bool useCookie = false)
            {
                using var request = new HttpRequestMessage(method, path);
                if (useCookie) request.Headers.Add("Cookie", session.Cookie);
                else request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
                if (body is not null) request.Content = JsonContent.Create(body);
                return await client.SendAsync(request);
            }

            public Task<HttpResponseMessage> SendRawAsync(HttpRequestMessage request, CancellationToken cancellationToken = default) => client.SendAsync(request, cancellationToken);

            public HttpClient CreateTransportClient(DelegatingHandler transport)
            {
                transport.InnerHandler = app.GetTestServer().CreateHandler();
                return new HttpClient(transport) { BaseAddress = new Uri("https://localhost") };
            }

            public async ValueTask DisposeAsync()
            {
                client.Dispose();
                await app.DisposeAsync();
            }
        }
    }
}
