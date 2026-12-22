namespace BlazorShop.Tests.Infrastructure.PostgreSql
{
    using System.Net;
    using System.Net.Http.Headers;
    using System.Net.Http.Json;
    using System.Data.Common;
    using System.IdentityModel.Tokens.Jwt;
    using System.Security.Claims;
    using System.Security.Cryptography;
    using System.Text.Json;
    using System.Threading.RateLimiting;

    using BlazorShop.API.Controllers;
    using BlazorShop.API.Demo;
    using BlazorShop.API.Options;
    using BlazorShop.API.RateLimiting;
    using BlazorShop.API.SessionObservation;
    using BlazorShop.Application;
    using BlazorShop.Application.DTOs;
    using BlazorShop.Application.DTOs.Admin.Users;
    using BlazorShop.Application.DTOs.UserIdentity;
    using BlazorShop.Application.Options;
    using BlazorShop.Domain.Entities.Identity;
    using BlazorShop.Infrastructure;
    using BlazorShop.Infrastructure.Authentication;
    using BlazorShop.Infrastructure.Data;

    using Microsoft.AspNetCore.Builder;
    using Microsoft.AspNetCore.DataProtection;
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
    public sealed partial class RefreshEligibilityHttpTests(PostgreSqlFixture database)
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
        [InlineData("User", null, HttpStatusCode.Forbidden)]
        [InlineData("Admin", null, HttpStatusCode.OK)]
        [InlineData("User", "Admin", HttpStatusCode.OK)]
        public async Task NormalLoginAndRefresh_PreserveRolesAndLogout(string role, string? additionalRole, HttpStatusCode adminStatus)
        {
            await using var host = await IdentityHttpHost.CreateAsync(database.ConnectionString);
            string[] assignedRoles = additionalRole is null ? [role] : [role, additionalRole];
            var user = await host.CreateUserAsync(role, additionalRoles: assignedRoles[1..]);
            var login = await host.LoginAsync(user);
            var session = await host.RotateAsync(login);
            Assert.False(login.Cookie == session.Cookie);
            foreach (var issued in new[] { login, session })
            {
                AssertRoleClaims(issued, assignedRoles);
                using var adminResponse = await host.SendAsync(HttpMethod.Get, "/api/admin/users/roles", issued);
                Assert.Equal(adminStatus, adminResponse.StatusCode);
            }
            using var customerResponse = await host.SendAsync(HttpMethod.Get, "/test/customer", session);
            Assert.Equal(HttpStatusCode.NoContent, customerResponse.StatusCode);
            using var logout = await host.SendAsync(HttpMethod.Post, "/api/authentication/logout", session, useCookie: true);
            Assert.Equal(HttpStatusCode.OK, logout.StatusCode);
            using var repeatedLogout = await host.SendAsync(HttpMethod.Post, "/api/authentication/logout", session, useCookie: true);
            Assert.Equal(HttpStatusCode.OK, repeatedLogout.StatusCode);
            using var stale = await host.RefreshAsync(session);
            Assert.Equal(HttpStatusCode.BadRequest, stale.StatusCode);
            await AssertRejectedAsync(stale);
        }

        [Fact]
        public async Task AdminRemoval_RevokesOldSession_NewLoginAndRefreshUseCurrentRoles()
        {
            await using var host = await IdentityHttpHost.CreateAsync(database.ConnectionString);
            var user = await host.CreateUserAsync("User", additionalRoles: ["Admin"]);
            var admin = await host.LoginAsync(await host.CreateUserAsync("Admin"));
            var login = await host.LoginAsync(user);
            AssertRoleClaims(login, ["User", "Admin"]);

            using var changed = await host.SendAsync(HttpMethod.Put, $"/api/admin/users/{user.Id}/roles", admin,
                new UpdateUserRolesDto { Roles = ["User"] });
            Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
            using var oldAccess = await host.SendAsync(HttpMethod.Get, "/api/admin/users/roles", login);
            Assert.Equal(HttpStatusCode.Unauthorized, oldAccess.StatusCode);
            using var staleRefresh = await host.RefreshAsync(login);
            Assert.Equal(HttpStatusCode.BadRequest, staleRefresh.StatusCode);
            await AssertRejectedAsync(staleRefresh);
            await host.AssertAllRevokedAsync(user);

            var current = await host.LoginAsync(user);
            AssertRoleClaims(current, ["User"]);
            var refreshed = await host.RotateAsync(current);
            AssertRoleClaims(refreshed, ["User"]);
            using var forbidden = await host.SendAsync(HttpMethod.Get, "/api/admin/users/roles", refreshed);
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        }

        [Fact]
        public async Task NoAssignedRoles_DeniesLoginAndRefresh()
        {
            await using var host = await IdentityHttpHost.CreateAsync(database.ConnectionString);
            var user = await host.CreateUserAsync("User");
            var login = await host.LoginAsync(user);
            await using (var scope = host.Services.CreateAsyncScope())
            {
                var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
                var stored = await users.FindByIdAsync(user.Id);
                Assert.NotNull(stored);
                Assert.True((await users.RemoveFromRoleAsync(stored, "User")).Succeeded);
            }

            await host.AssertLoginDeniedAsync(user);
            using var refresh = await host.RefreshAsync(login);
            Assert.Equal(HttpStatusCode.BadRequest, refresh.StatusCode);
            await AssertRejectedAsync(refresh);
            Assert.Equal(1, await host.TokenCountAsync(user));
            await host.AssertAllRevokedAsync(user);
        }

        [Fact]
        public async Task ModifiedRoleClaims_AreRejectedByBearerSignatureValidation()
        {
            await using var host = await IdentityHttpHost.CreateAsync(database.ConnectionString);
            var login = await host.LoginAsync(await host.CreateUserAsync("User"));
            var jwt = new JwtSecurityTokenHandler().ReadJwtToken(login.AccessToken);
            jwt.Payload[ClaimTypes.Role] = new[] { "User", "Admin" };
            var tampered = login with { AccessToken = $"{jwt.RawHeader}.{jwt.EncodedPayload}.{jwt.RawSignature}" };

            using var denied = await host.SendAsync(HttpMethod.Get, "/api/admin/users/roles", tampered);
            Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        }

        private static void AssertRoleClaims(Session session, string[] roles)
        {
            var actual = new JwtSecurityTokenHandler().ReadJwtToken(session.AccessToken).Claims
                .Where(claim => claim.Type == ClaimTypes.Role).Select(claim => claim.Value);
            Assert.Equal(roles.Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal));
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
        public async Task Lock_ImmediatelyRejectsExistingAccessJwt_UnlockAndFreshLoginWorkAtOnce()
        {
            // Owner-approved policy (WP2b): the security stamp invalidates access JWTs immediately.
            await using var host = await IdentityHttpHost.CreateAsync(database.ConnectionString);
            var user = await host.CreateUserAsync("User");
            var session = await host.LoginAsync(user);
            var admin = await host.LoginAsync(await host.CreateUserAsync("Admin"));
            using var warm = await host.SendAsync(HttpMethod.Get, "/test/customer", session);
            Assert.Equal(HttpStatusCode.NoContent, warm.StatusCode);
            using var locked = await host.AdminAsync(admin, user.Id, "lock", new UserLockRequestDto());
            Assert.Equal(HttpStatusCode.OK, locked.StatusCode);
            using var existingAccess = await host.SendAsync(HttpMethod.Get, "/test/customer", session);
            Assert.Equal(HttpStatusCode.Unauthorized, existingAccess.StatusCode);
            using var denied = await host.RefreshAsync(session);
            Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
            // The rejected request re-cached the locked state; unlock must evict it at once.
            using var unlocked = await host.AdminAsync(admin, user.Id, "unlock");
            Assert.Equal(HttpStatusCode.OK, unlocked.StatusCode);
            var fresh = await host.LoginAsync(user);
            using var freshAccess = await host.SendAsync(HttpMethod.Get, "/test/customer", fresh);
            Assert.Equal(HttpStatusCode.NoContent, freshAccess.StatusCode);
        }

        [Fact]
        public async Task PasswordChange_ContinuesCallerFamily_RevokesOtherFamilies_RoleChangeRequiresFreshSignIn()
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
            // A role change rotates the stamp: the old JWT and refresh family end immediately and
            // only a fresh sign-in carries the new role (WP2b).
            using var oldRole = await host.SendAsync(HttpMethod.Get, "/api/admin/users/roles", session);
            Assert.Equal(HttpStatusCode.Unauthorized, oldRole.StatusCode);
            using var staleRefresh = await host.RefreshAsync(session);
            Assert.Equal(HttpStatusCode.BadRequest, staleRefresh.StatusCode);
            var current = await host.LoginAsync(user, password: IdentityHttpHost.ChangedPassword);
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

        [Theory]
        [InlineData(null, 15)]
        [InlineData("5", 5)]
        public async Task AccessJwt_ExpiresAtTheConfiguredLifetime(string? configuredMinutes, int expectedMinutes)
        {
            var settings = configuredMinutes is null
                ? null
                : new Dictionary<string, string?> { ["Runtime:Security:AccessTokenLifetimeMinutes"] = configuredMinutes };
            await using var host = await IdentityHttpHost.CreateAsync(database.ConnectionString, settings: settings);
            var user = await host.CreateUserAsync("User");
            var before = DateTime.UtcNow.AddSeconds(-1);
            var session = await host.LoginAsync(user);
            var after = DateTime.UtcNow.AddSeconds(1);

            var jwt = new JwtSecurityTokenHandler().ReadJwtToken(session.AccessToken);
            Assert.InRange(jwt.ValidTo, before.AddMinutes(expectedMinutes), after.AddMinutes(expectedMinutes));
            Assert.Equal(await host.CurrentStampHashAsync(user), jwt.Claims.Single(claim => claim.Type == "sstamp").Value);
            var rotated = new JwtSecurityTokenHandler().ReadJwtToken((await host.RotateAsync(session)).AccessToken);
            Assert.True(rotated.ValidTo <= DateTime.UtcNow.AddMinutes(expectedMinutes).AddSeconds(1));
        }

        [Theory]
        [InlineData("missing")]
        [InlineData("mismatched")]
        public async Task AccessJwt_WithoutTheCurrentStampClaim_IsRejected(string variant)
        {
            await using var host = await IdentityHttpHost.CreateAsync(database.ConnectionString);
            var user = await host.CreateUserAsync("User");
            var session = await host.LoginAsync(user);
            // A validly signed token for a real account, as issued before stamp binding existed
            // or after the stamp changed.
            var forged = host.SignAccessToken(user, "User", variant == "missing" ? null : new string('0', 64));

            using var rejected = await host.SendAsync(HttpMethod.Get, "/test/customer", session with { AccessToken = forged });
            Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
            using var accepted = await host.SendAsync(HttpMethod.Get, "/test/customer", session);
            Assert.Equal(HttpStatusCode.NoContent, accepted.StatusCode);
        }

        [Fact]
        public async Task PasswordChange_ImmediatelyRejectsPreviouslyIssuedAccessJwt_CallerContinues()
        {
            await using var host = await IdentityHttpHost.CreateAsync(database.ConnectionString);
            var user = await host.CreateUserAsync("User");
            var attacker = await host.LoginAsync(user);
            var caller = await host.LoginAsync(user);
            // Warm the per-instance cache with the pre-change stamp.
            using var warm = await host.SendAsync(HttpMethod.Get, "/test/customer", attacker);
            Assert.Equal(HttpStatusCode.NoContent, warm.StatusCode);

            using var response = await host.ChangePasswordAsync(caller, presentCookie: true);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var continued = await IdentityHttpHost.ReadPasswordChangeSessionAsync(response);

            using var attackerAccess = await host.SendAsync(HttpMethod.Get, "/test/customer", attacker);
            Assert.Equal(HttpStatusCode.Unauthorized, attackerAccess.StatusCode);
            using var callerOldAccess = await host.SendAsync(HttpMethod.Get, "/test/customer", caller);
            Assert.Equal(HttpStatusCode.Unauthorized, callerOldAccess.StatusCode);
            using var callerNewAccess = await host.SendAsync(HttpMethod.Get, "/test/customer", continued);
            Assert.Equal(HttpStatusCode.NoContent, callerNewAccess.StatusCode);
            using var attackerRefresh = await host.RefreshAsync(attacker);
            Assert.Equal(HttpStatusCode.BadRequest, attackerRefresh.StatusCode);
        }

        [Theory]
        [InlineData("lock")]
        [InlineData("deactivate")]
        [InlineData("roles")]
        [InlineData("require-password-change")]
        public async Task AdminSessionEndingAction_RotatesStamp_RevokesRefresh_AndRejectsAccessJwtImmediately(string action)
        {
            await using var host = await IdentityHttpHost.CreateAsync(database.ConnectionString);
            var user = await host.CreateUserAsync("User");
            var first = await host.LoginAsync(user);
            var second = await host.LoginAsync(user);
            var admin = await host.LoginAsync(await host.CreateUserAsync("Admin"));
            var stampBefore = await host.CurrentStampHashAsync(user);
            using var warm = await host.SendAsync(HttpMethod.Get, "/test/customer", first);
            Assert.Equal(HttpStatusCode.NoContent, warm.StatusCode);

            using var changed = action switch
            {
                "lock" => await host.AdminAsync(admin, user.Id, "lock", new UserLockRequestDto()),
                "deactivate" => await host.SendAsync(HttpMethod.Delete, $"/api/admin/users/{user.Id}", admin),
                "roles" => await host.SendAsync(HttpMethod.Put, $"/api/admin/users/{user.Id}/roles", admin,
                    new UpdateUserRolesDto { Roles = ["Admin"] }),
                _ => await host.AdminAsync(admin, user.Id, "require-password-change"),
            };
            Assert.Equal(HttpStatusCode.OK, changed.StatusCode);

            Assert.NotEqual(stampBefore, await host.CurrentStampHashAsync(user));
            await host.AssertAllRevokedAsync(user);
            foreach (var session in new[] { first, second })
            {
                using var access = await host.SendAsync(HttpMethod.Get, "/test/customer", session);
                Assert.Equal(HttpStatusCode.Unauthorized, access.StatusCode);
                using var refresh = await host.RefreshAsync(session);
                Assert.Equal(HttpStatusCode.BadRequest, refresh.StatusCode);
            }

            using var adminAccess = await host.SendAsync(HttpMethod.Get, "/api/admin/users/roles", admin);
            Assert.Equal(HttpStatusCode.OK, adminAccess.StatusCode);
        }

        [Fact]
        public async Task RequiredPasswordChange_WrongPassword_ReturnsTheGenericLoginError_WithoutTicket()
        {
            await using var host = await IdentityHttpHost.CreateAsync(database.ConnectionString);
            var user = await host.CreateUserAsync("User");
            await host.SetRequirePasswordChangeAsync(user);

            using var response = await host.LoginRawAsync(user, "Incorrect-password-123!");

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("Invalid credentials.", body.RootElement.GetProperty("message").GetString());
            Assert.False(body.RootElement.GetProperty("requiresPasswordChange").GetBoolean());
            Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("passwordChangeTicket").ValueKind);
            Assert.False(response.Headers.Contains("Set-Cookie"));
        }

        [Theory]
        [InlineData("locked-out")]
        [InlineData("unconfirmed")]
        public async Task RequiredPasswordChange_IneligibleAccount_DoesNotReceiveATicket(string state)
        {
            await using var host = await IdentityHttpHost.CreateAsync(database.ConnectionString);
            var user = await host.CreateUserAsync("User");
            await host.SetRequirePasswordChangeAsync(user);
            if (state == "locked-out") await host.LockOutAsync(user);
            else await host.SetConfirmationAsync(user, false);

            using var response = await host.LoginRawAsync(user, IdentityHttpHost.Password);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.False(body.RootElement.GetProperty("requiresPasswordChange").GetBoolean());
            Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("passwordChangeTicket").ValueKind);
            Assert.False(response.Headers.Contains("Set-Cookie"));
        }

        [Fact]
        public async Task RequiredPasswordChange_ValidPassword_ReturnsTicket_WithoutTokenOrCookie()
        {
            await using var host = await IdentityHttpHost.CreateAsync(database.ConnectionString);
            var user = await host.CreateUserAsync("User");
            await host.SetRequirePasswordChangeAsync(user);

            using var response = await host.LoginRawAsync(user, IdentityHttpHost.Password);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.False(body.RootElement.GetProperty("success").GetBoolean());
            Assert.True(body.RootElement.GetProperty("requiresPasswordChange").GetBoolean());
            Assert.False(string.IsNullOrWhiteSpace(body.RootElement.GetProperty("passwordChangeTicket").GetString()));
            Assert.True(string.IsNullOrEmpty(body.RootElement.GetProperty("token").GetString()));
            Assert.True(string.IsNullOrEmpty(body.RootElement.GetProperty("refreshToken").GetString()));
            Assert.False(response.Headers.Contains("Set-Cookie"));
            Assert.Equal(0, await host.TokenCountAsync(user));
        }

        [Fact]
        public async Task RequiredPasswordChange_AdminFlag_TicketCompletion_ClearsFlagRotatesStampAndAllowsNewLogin()
        {
            await using var host = await IdentityHttpHost.CreateAsync(database.ConnectionString);
            var user = await host.CreateUserAsync("User");
            var existing = await host.LoginAsync(user);
            var admin = await host.LoginAsync(await host.CreateUserAsync("Admin"));
            using var flagged = await host.AdminAsync(admin, user.Id, "require-password-change");
            Assert.Equal(HttpStatusCode.OK, flagged.StatusCode);
            var ticket = await host.LoginForPasswordChangeTicketAsync(user);
            var stampBefore = await host.CurrentStampHashAsync(user);

            using var completed = await host.CompleteRequiredPasswordChangeAsync(ticket);

            Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
            Assert.False(completed.Headers.Contains("Set-Cookie"));
            using (var body = JsonDocument.Parse(await completed.Content.ReadAsStringAsync()))
            {
                Assert.True(body.RootElement.GetProperty("success").GetBoolean());
                Assert.False(body.RootElement.TryGetProperty("token", out _));
            }

            Assert.False(await host.RequiresPasswordChangeAsync(user));
            Assert.NotEqual(stampBefore, await host.CurrentStampHashAsync(user));
            await host.AssertAllRevokedAsync(user);
            using var oldRefresh = await host.RefreshAsync(existing);
            Assert.Equal(HttpStatusCode.BadRequest, oldRefresh.StatusCode);
            await host.AssertLoginDeniedAsync(user);
            var session = await host.LoginAsync(user, password: IdentityHttpHost.ChangedPassword);
            using var access = await host.SendAsync(HttpMethod.Get, "/test/customer", session);
            Assert.Equal(HttpStatusCode.NoContent, access.StatusCode);
        }

        [Fact]
        public async Task RequiredPasswordChange_TicketIsSingleUse()
        {
            await using var host = await IdentityHttpHost.CreateAsync(database.ConnectionString);
            var user = await host.CreateUserAsync("User");
            await host.SetRequirePasswordChangeAsync(user);
            var ticket = await host.LoginForPasswordChangeTicketAsync(user);
            using var first = await host.CompleteRequiredPasswordChangeAsync(ticket);
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            // Even with the flag set again, the old ticket is bound to the superseded stamp.
            await host.SetRequirePasswordChangeAsync(user);

            using var replay = await host.CompleteRequiredPasswordChangeAsync(ticket,
                currentPassword: IdentityHttpHost.ChangedPassword, newPassword: "Replayed-isolated-password-789!");

            Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);
            Assert.True(await host.RequiresPasswordChangeAsync(user));
        }

        [Theory]
        [InlineData("expired")]
        [InlineData("tampered")]
        [InlineData("wrong-demo-scope")]
        [InlineData("wrong-current-password")]
        public async Task RequiredPasswordChange_InvalidCompletion_FailsAndKeepsTheFlag(string variant)
        {
            await using var host = await IdentityHttpHost.CreateAsync(database.ConnectionString);
            var user = await host.CreateUserAsync("User");
            await host.SetRequirePasswordChangeAsync(user);
            var stampBefore = await host.CurrentStampHashAsync(user);
            var valid = await host.LoginForPasswordChangeTicketAsync(user);
            var ticket = variant switch
            {
                "expired" => await host.IssueTicketAsync(user,
                    issuedAt: DateTimeOffset.UtcNow - PasswordChangeTicketService.Lifetime - TimeSpan.FromSeconds(1)),
                "tampered" => valid[..^2] + (valid[^2] == 'A' ? 'B' : 'A') + valid[^1],
                "wrong-demo-scope" => await host.IssueTicketAsync(user, demoSessionId: "another-demo-session"),
                _ => valid,
            };

            using var response = await host.CompleteRequiredPasswordChangeAsync(ticket,
                currentPassword: variant == "wrong-current-password" ? "Incorrect-password-123!" : IdentityHttpHost.Password);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.True(await host.RequiresPasswordChangeAsync(user));
            Assert.Equal(stampBefore, await host.CurrentStampHashAsync(user));
            // The valid ticket still works afterwards: a failed attempt does not consume it.
            using var retry = await host.CompleteRequiredPasswordChangeAsync(valid);
            Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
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
                Action<IServiceCollection>? configureServices = null, IDictionary<string, string?>? settings = null)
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
                if (settings is not null) builder.Configuration.AddInMemoryCollection(settings);
                builder.Services.AddApplication(builder.Configuration);
                builder.Services.AddInfrastructure(builder.Configuration);
                // Background work stays off so HTTP tests are deterministic; the sweeper has its
                // own tests (CheckoutIdempotencyPostgreSqlTests.Sweeper).
                builder.Services.Configure<StripeCheckoutSweeperOptions>(options => options.Enabled = false);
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
                // Isolated from rate limiting, like the AuthApi no-op policy below; the user-keyed
                // limits have their own tests (UserRateLimitingHttpTests).
                builder.Services.Configure<ApiRuntimeOptions>(options => options.RateLimiting.Enabled = false);
                builder.Services.AddUserRateLimiting();
                builder.Services.AddAuthorization();
                builder.Services.AddControllers().AddApplicationPart(typeof(AuthenticationController).Assembly);
                builder.Services.AddRateLimiter(options => options.AddPolicy("AuthApi",
                    _ => RateLimitPartition.GetNoLimiter("isolated-test")));
                // Keys stay in memory: tests never write a key ring to the machine profile.
                builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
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

            public async Task<TestUser> CreateUserAsync(string role, bool confirmed = true, params string[] additionalRoles)
            {
                await using var scope = app.Services.CreateAsyncScope();
                var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
                string[] assignedRoles = [role, ..additionalRoles];
                foreach (var assignedRole in assignedRoles)
                {
                    if (!await roles.RoleExistsAsync(assignedRole))
                    {
                        Assert.True((await roles.CreateAsync(new IdentityRole(assignedRole))).Succeeded);
                    }
                }

                var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
                var email = $"identity-{Guid.NewGuid():N}@example.test";
                var user = new AppUser { UserName = email, Email = email, EmailConfirmed = confirmed, FullName = "Isolated User" };
                Assert.True((await users.CreateAsync(user, Password)).Succeeded);
                Assert.True((await users.AddToRolesAsync(user, assignedRoles)).Succeeded);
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

            // Signs an access JWT with the host's real key, for tokens the API would never issue.
            public string SignAccessToken(TestUser user, string role, string? stampHash)
            {
                var claims = new List<System.Security.Claims.Claim>
                {
                    new(System.Security.Claims.ClaimTypes.NameIdentifier, user.Id),
                    new(System.Security.Claims.ClaimTypes.Email, user.Email),
                    new(System.Security.Claims.ClaimTypes.Role, role),
                };
                if (stampHash is not null) claims.Add(new("sstamp", stampHash));
                return new BlazorShop.Infrastructure.Repositories.Authentication.AppTokenManager(
                    null!, app.Services.GetRequiredService<IConfiguration>(), null!).GenerateAccessToken(claims);
            }

            public async Task<HttpResponseMessage> LoginRawAsync(TestUser user, string password) =>
                await client.PostAsJsonAsync("/api/authentication/login", new LoginUser { Email = user.Email, Password = password });

            public async Task<string> LoginForPasswordChangeTicketAsync(TestUser user)
            {
                using var response = await LoginRawAsync(user, Password);
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                Assert.True(body.RootElement.GetProperty("requiresPasswordChange").GetBoolean());
                var ticket = body.RootElement.GetProperty("passwordChangeTicket").GetString();
                Assert.False(string.IsNullOrWhiteSpace(ticket));
                return ticket!;
            }

            public async Task<HttpResponseMessage> CompleteRequiredPasswordChangeAsync(string ticket, string currentPassword = Password,
                string newPassword = ChangedPassword) =>
                await client.PostAsJsonAsync("/api/authentication/required-password-change", new CompleteRequiredPasswordChange
                {
                    Ticket = ticket,
                    CurrentPassword = currentPassword,
                    NewPassword = newPassword,
                    ConfirmPassword = newPassword,
                });

            // Issues a ticket with this host's key ring at another time or for another demo scope.
            public async Task<string> IssueTicketAsync(TestUser user, DateTimeOffset? issuedAt = null, string? demoSessionId = null)
            {
                await using var scope = app.Services.CreateAsyncScope();
                var stored = await scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>().FindByIdAsync(user.Id);
                Assert.NotNull(stored);
                var service = new BlazorShop.Infrastructure.Authentication.PasswordChangeTicketService(
                    app.Services.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(),
                    new FixedDemoScope(demoSessionId),
                    new FixedTime(issuedAt ?? DateTimeOffset.UtcNow));
                return service.Issue(stored);
            }

            public async Task SetRequirePasswordChangeAsync(TestUser user)
            {
                await using var scope = app.Services.CreateAsyncScope();
                var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
                var stored = await users.FindByIdAsync(user.Id);
                Assert.NotNull(stored);
                stored.RequirePasswordChange = true;
                Assert.True((await users.UpdateAsync(stored)).Succeeded);
            }

            public async Task<bool> RequiresPasswordChangeAsync(TestUser user)
            {
                await using var scope = app.Services.CreateAsyncScope();
                return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Users.AsNoTracking()
                    .Where(item => item.Id == user.Id).Select(item => item.RequirePasswordChange).SingleAsync();
            }

            public async Task LockOutAsync(TestUser user)
            {
                await using var scope = app.Services.CreateAsyncScope();
                var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
                var stored = await users.FindByIdAsync(user.Id);
                Assert.NotNull(stored);
                Assert.True((await users.SetLockoutEndDateAsync(stored, DateTimeOffset.UtcNow.AddHours(1))).Succeeded);
            }

            private sealed class FixedDemoScope(string? sessionId) : BlazorShop.Application.Services.Contracts.Demo.IDemoRequestContext
            {
                public bool IsDemo => sessionId is not null;

                public string? SessionId => sessionId;

                public void EndAfterRequest()
                {
                }
            }

            private sealed class FixedTime(DateTimeOffset now) : TimeProvider
            {
                public override DateTimeOffset GetUtcNow() => now;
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
