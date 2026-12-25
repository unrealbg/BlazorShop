namespace BlazorShop.Tests.Infrastructure.PostgreSql
{
    using System.Collections.Concurrent;
    using System.Net;
    using System.Net.Http.Headers;
    using System.Net.Http.Json;

    using BlazorShop.Application.DTOs;
    using BlazorShop.Application.DTOs.UserIdentity;
    using BlazorShop.Application.Options;
    using BlazorShop.Application.Services.Authentication;
    using BlazorShop.Domain.Contracts;
    using BlazorShop.Domain.Contracts.Authentication;
    using BlazorShop.Domain.Entities.Identity;

    using Microsoft.AspNetCore.Identity;
    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.DependencyInjection;

    using Npgsql;

    using Xunit;

    // Verified change of the sign-in email (WP6a), through the real API, Identity and PostgreSQL.
    // A partial of this class so the CI PostgreSQL 16 filter and the refresh-security verifier
    // cover it. Only the email sender is replaced: it records every message.
    public sealed partial class RefreshEligibilityHttpTests
    {
        private const string RequestEmailChangePath = "/api/authentication/change-email/request";
        private const string ConfirmEmailChangePath = "/api/authentication/change-email/confirm";

        [Fact]
        public async Task UpdateProfile_ChangesNameAndPhone_ButNeverTheSignInEmail()
        {
            var mail = new RecordingEmailService();
            await using var host = await CreateEmailChangeHostAsync(mail);
            var user = await host.CreateUserAsync("User");
            var session = await host.LoginAsync(user);

            using var omitted = await host.SendAsync(HttpMethod.Post, "/api/authentication/update-profile", session,
                new UpdateProfile { FullName = "Renamed Customer", PhoneNumber = "+359888111222" });
            using var matching = await host.SendAsync(HttpMethod.Post, "/api/authentication/update-profile", session,
                new UpdateProfile { FullName = "Renamed Again", Email = user.Email.ToUpperInvariant(), PhoneNumber = "+359888111222" });
            using var different = await host.SendAsync(HttpMethod.Post, "/api/authentication/update-profile", session,
                new UpdateProfile { FullName = "Takeover", Email = $"other-{Guid.NewGuid():N}@example.test" });

            Assert.Equal(HttpStatusCode.OK, omitted.StatusCode);
            Assert.Equal(HttpStatusCode.OK, matching.StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, different.StatusCode);
            Assert.Equal("Use Change email to change your email address.", (await different.Content.ReadFromJsonAsync<ServiceResponse>())!.Message);
            var stored = await ReadUserAsync(user.Id);
            Assert.Equal("Renamed Again", stored.FullName);
            Assert.Equal("+359888111222", stored.PhoneNumber);
            Assert.Equal(user.Email, stored.Email);
            Assert.Equal(user.Email, stored.UserName);
            Assert.Empty(mail.Messages);
        }

        [Fact]
        public async Task Profile_ReturnsOnlyTheCallersSavedAddress_AndAnOlderClientCannotEraseIt()
        {
            await using var host = await CreateEmailChangeHostAsync(new RecordingEmailService());
            var user = await host.CreateUserAsync("User");
            var session = await host.LoginAsync(user);
            var other = await host.LoginAsync(await host.CreateUserAsync("User"));
            var address = new DefaultShippingAddress { AddressLine1 = "10 Test Street", City = "Sofia", PostalCode = "1000", Country = "Bulgaria" };

            using var saved = await host.SendAsync(HttpMethod.Post, "/api/authentication/update-profile", session,
                new UpdateProfile { FullName = "Address Customer", PhoneNumber = "+359888111222", DefaultShippingAddress = address with { City = " Sofia " } });
            using var olderClient = await host.SendAsync(HttpMethod.Post, "/api/authentication/update-profile", session,
                new { fullName = "Address Customer", phoneNumber = "+359888111222" });
            using var tooLong = await host.SendAsync(HttpMethod.Post, "/api/authentication/update-profile", session,
                new UpdateProfile { FullName = "Address Customer", DefaultShippingAddress = address with { PostalCode = new string('1', 33) } });

            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
            Assert.Equal(HttpStatusCode.OK, olderClient.StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
            using var own = await host.SendAsync(HttpMethod.Get, "/api/authentication/profile", session);
            Assert.Equal(HttpStatusCode.OK, own.StatusCode);
            Assert.True(own.Headers.CacheControl!.NoStore);
            var profile = (await own.Content.ReadFromJsonAsync<UserProfile>())!;
            Assert.Equal((user.Email, "+359888111222", address), (profile.Email, profile.PhoneNumber, profile.DefaultShippingAddress));
            using var others = await host.SendAsync(HttpMethod.Get, "/api/authentication/profile", other);
            Assert.Equal(new DefaultShippingAddress(), (await others.Content.ReadFromJsonAsync<UserProfile>())!.DefaultShippingAddress);
            using var anonymous = await host.SendRawAsync(new HttpRequestMessage(HttpMethod.Get, "/api/authentication/profile"));
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

            using var cleared = await host.SendAsync(HttpMethod.Post, "/api/authentication/update-profile", session,
                new UpdateProfile { FullName = "Address Customer", DefaultShippingAddress = new DefaultShippingAddress { City = " " } });
            Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
            Assert.Null((await ReadUserAsync(user.Id)).ShippingCity);
        }

        [Fact]
        public async Task ChangeEmail_ConfirmedLink_SwitchesSignInEmail_EndsEverySession_AndNotifiesTheOldAddress()
        {
            var mail = new RecordingEmailService();
            await using var host = await CreateEmailChangeHostAsync(mail);
            var user = await host.CreateUserAsync("User");
            var session = await host.LoginAsync(user);
            var otherDevice = await host.LoginAsync(user);
            var before = await ReadUserAsync(user.Id);
            var newEmail = $"changed-{Guid.NewGuid():N}@example.test";

            using var requested = await RequestEmailChangeAsync(host, session, newEmail);

            Assert.Equal(HttpStatusCode.Accepted, requested.StatusCode);
            var confirmation = Assert.Single(mail.Messages);
            Assert.Equal(newEmail, confirmation.To);
            var link = ReadConfirmationLink(confirmation.Body);
            Assert.StartsWith("https://localhost/confirm-email-change#", link.Url, StringComparison.Ordinal);
            Assert.DoesNotContain("?", link.Url, StringComparison.Ordinal);
            Assert.Equal(user.Id, link.UserId);
            Assert.Equal(newEmail, link.Email);
            // Nothing changes until the link is confirmed.
            Assert.Equal(user.Email, (await ReadUserAsync(user.Id)).Email);
            Assert.Equal(2, await host.ActiveTokenCountAsync(user));

            using var confirmed = await ConfirmEmailChangeAsync(host, link);

            Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
            Assert.Equal("Email changed. Sign in with your new email address.", (await confirmed.Content.ReadFromJsonAsync<ServiceResponse>())!.Message);
            var after = await ReadUserAsync(user.Id);
            Assert.Equal(newEmail, after.Email);
            Assert.Equal(newEmail, after.UserName);
            Assert.Equal(newEmail.ToUpperInvariant(), after.NormalizedEmail);
            Assert.Equal(newEmail.ToUpperInvariant(), after.NormalizedUserName);
            Assert.True(after.EmailConfirmed);
            Assert.NotEqual(before.SecurityStamp, after.SecurityStamp);
            var notice = Assert.Single(mail.Messages, message => message.To == user.Email);
            Assert.Equal("Your sign-in email was changed", notice.Subject);
            Assert.DoesNotContain("token", notice.Body, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(0, await host.ActiveTokenCountAsync(user));
            using (var refresh = await host.RefreshAsync(otherDevice))
            {
                Assert.Equal(HttpStatusCode.BadRequest, refresh.StatusCode);
            }

            using (var staleAccess = await host.SendAsync(HttpMethod.Get, "/test/customer", session))
            {
                Assert.Equal(HttpStatusCode.Unauthorized, staleAccess.StatusCode);
            }

            await host.AssertLoginDeniedAsync(user);
            var renewed = await host.LoginAsync(user with { Email = newEmail });
            using var freshAccess = await host.SendAsync(HttpMethod.Get, "/test/customer", renewed);
            Assert.Equal(HttpStatusCode.NoContent, freshAccess.StatusCode);
        }

        [Fact]
        public async Task ChangeEmail_LinkIsSingleUse_AndAPasswordChangeVoidsIt()
        {
            var mail = new RecordingEmailService();
            await using var host = await CreateEmailChangeHostAsync(mail);
            var first = await host.CreateUserAsync("User");
            var firstSession = await host.LoginAsync(first);
            using (await RequestEmailChangeAsync(host, firstSession, $"replay-{Guid.NewGuid():N}@example.test"))
            {
            }

            var replayLink = ReadConfirmationLink(mail.Messages.Last().Body);
            using (var confirmed = await ConfirmEmailChangeAsync(host, replayLink))
            {
                Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
            }

            using var replay = await ConfirmEmailChangeAsync(host, replayLink);
            Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);
            Assert.Equal(EmailChangeService.InvalidLinkMessage, (await replay.Content.ReadFromJsonAsync<ServiceResponse>())!.Message);

            var second = await host.CreateUserAsync("User");
            var secondSession = await host.LoginAsync(second);
            using (await RequestEmailChangeAsync(host, secondSession, $"voided-{Guid.NewGuid():N}@example.test"))
            {
            }

            var voidedLink = ReadConfirmationLink(mail.Messages.Last().Body);
            using (var passwordChanged = await host.ChangePasswordAsync(secondSession, presentCookie: true))
            {
                Assert.Equal(HttpStatusCode.OK, passwordChanged.StatusCode);
            }

            using var voided = await ConfirmEmailChangeAsync(host, voidedLink);
            Assert.Equal(HttpStatusCode.BadRequest, voided.StatusCode);
            Assert.Equal(second.Email, (await ReadUserAsync(second.Id)).Email);
        }

        [Fact]
        public async Task ChangeEmail_Request_RefusesAWrongPasswordTheSameAddressAndATakenAddress()
        {
            var mail = new RecordingEmailService();
            await using var host = await CreateEmailChangeHostAsync(mail);
            var user = await host.CreateUserAsync("User");
            var other = await host.CreateUserAsync("User");
            var session = await host.LoginAsync(user);

            using var wrongPassword = await RequestEmailChangeAsync(host, session, $"wrong-{Guid.NewGuid():N}@example.test", "Not-the-password-1!");
            using var sameAddress = await RequestEmailChangeAsync(host, session, user.Email.ToUpperInvariant());
            using var taken = await RequestEmailChangeAsync(host, session, other.Email);

            Assert.Equal(HttpStatusCode.BadRequest, wrongPassword.StatusCode);
            Assert.Equal("The current password is incorrect.", (await wrongPassword.Content.ReadFromJsonAsync<ServiceResponse>())!.Message);
            Assert.Equal(HttpStatusCode.BadRequest, sameAddress.StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, taken.StatusCode);
            Assert.Equal("This email address is already in use.", (await taken.Content.ReadFromJsonAsync<ServiceResponse>())!.Message);
            Assert.Empty(mail.Messages);
            // A wrong password is not a failed sign-in: it never counts towards lockout.
            Assert.Equal(0, (await ReadUserAsync(user.Id)).AccessFailedCount);
            Assert.Equal(1, await host.ActiveTokenCountAsync(user));
        }

        [Fact]
        public async Task ChangeEmail_AddressClaimedBeforeConfirmation_RollsBackEverything()
        {
            var mail = new RecordingEmailService();
            await using var host = await CreateEmailChangeHostAsync(mail);
            var user = await host.CreateUserAsync("User");
            var session = await host.LoginAsync(user);
            var target = $"claimed-{Guid.NewGuid():N}@example.test";
            using (var requested = await RequestEmailChangeAsync(host, session, target))
            {
                Assert.Equal(HttpStatusCode.Accepted, requested.StatusCode);
            }

            var link = ReadConfirmationLink(mail.Messages.Single().Body);
            var stampBefore = (await ReadUserAsync(user.Id)).SecurityStamp;
            await CreateUserWithEmailAsync(host, target);

            using var confirmed = await ConfirmEmailChangeAsync(host, link);

            Assert.Equal(HttpStatusCode.BadRequest, confirmed.StatusCode);
            var after = await ReadUserAsync(user.Id);
            Assert.Equal(user.Email, after.Email);
            Assert.Equal(user.Email, after.UserName);
            Assert.Equal(stampBefore, after.SecurityStamp);
            Assert.Equal(1, await host.ActiveTokenCountAsync(user));
            Assert.Single(mail.Messages);
        }

        [Fact]
        public async Task ChangeEmail_ConcurrentConfirmationsOfOneAddress_OnlyOneAccountGetsIt()
        {
            var mail = new RecordingEmailService();
            await using var host = await CreateEmailChangeHostAsync(mail);
            var first = await host.CreateUserAsync("User");
            var second = await host.CreateUserAsync("User");
            var target = $"contested-{Guid.NewGuid():N}@example.test";
            using (await RequestEmailChangeAsync(host, await host.LoginAsync(first), target))
            {
            }

            using (await RequestEmailChangeAsync(host, await host.LoginAsync(second), target))
            {
            }

            var links = mail.Messages.Select(message => ReadConfirmationLink(message.Body)).ToArray();
            Assert.Equal(2, links.Length);

            var responses = await Task.WhenAll(links.Select(link => ConfirmEmailChangeAsync(host, link)));

            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.BadRequest);
            var owners = new[] { await ReadUserAsync(first.Id), await ReadUserAsync(second.Id) };
            var winner = Assert.Single(owners, owner => owner.Email == target);
            Assert.Equal(target, winner.UserName);
            var loser = Assert.Single(owners, owner => owner.Email != target);
            Assert.Equal(loser.Email, loser.UserName);
            Assert.Contains(loser.Email, new[] { first.Email, second.Email });
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }

        [Fact]
        public async Task ChangeEmail_UniqueUserNameIndex_CatchesAnAddressClaimedByAnUncommittedTransaction()
        {
            var mail = new RecordingEmailService();
            await using var host = await CreateEmailChangeHostAsync(mail);
            var user = await host.CreateUserAsync("User");
            var session = await host.LoginAsync(user);
            var target = $"uncommitted-{Guid.NewGuid():N}@example.test";
            using (await RequestEmailChangeAsync(host, session, target))
            {
            }

            var link = ReadConfirmationLink(mail.Messages.Single().Body);

            // Another transaction claims the address but has not committed: the confirmation's
            // in-use check cannot see it, so only the unique user name index can stop it.
            await using var claimant = new NpgsqlConnection(database.ConnectionString);
            await claimant.OpenAsync();
            await using var claim = await claimant.BeginTransactionAsync();
            await using (var insert = new NpgsqlCommand("""
                INSERT INTO "AspNetUsers"
                    ("Id", "FullName", "UserName", "NormalizedUserName", "Email", "NormalizedEmail", "EmailConfirmed",
                     "SecurityStamp", "PhoneNumberConfirmed", "TwoFactorEnabled", "LockoutEnabled", "AccessFailedCount",
                     "CreatedOn", "RequirePasswordChange")
                VALUES (@id, 'Uncommitted claimant', @email, @normalized, @email, @normalized, TRUE,
                        @stamp, FALSE, FALSE, TRUE, 0, now(), FALSE)
                """, claimant, claim))
            {
                insert.Parameters.AddWithValue("id", Guid.NewGuid().ToString());
                insert.Parameters.AddWithValue("email", target);
                insert.Parameters.AddWithValue("normalized", target.ToUpperInvariant());
                insert.Parameters.AddWithValue("stamp", Guid.NewGuid().ToString("N"));
                Assert.Equal(1, await insert.ExecuteNonQueryAsync());
            }

            var confirmation = ConfirmEmailChangeAsync(host, link);
            await WaitForLockWaitAsync();
            await claim.CommitAsync();
            using var confirmed = await confirmation;

            Assert.Equal(HttpStatusCode.BadRequest, confirmed.StatusCode);
            Assert.Equal(EmailChangeService.InvalidLinkMessage, (await confirmed.Content.ReadFromJsonAsync<ServiceResponse>())!.Message);
            var after = await ReadUserAsync(user.Id);
            Assert.Equal(user.Email, after.Email);
            Assert.Equal(user.Email, after.UserName);
            Assert.Equal(1, await host.ActiveTokenCountAsync(user));
            await using var assertion = database.CreateContext();
            Assert.Equal(1, await assertion.Users.CountAsync(item => item.NormalizedUserName == target.ToUpperInvariant()));
        }

        [Fact]
        public async Task ChangeEmail_LockedOutAccount_CannotConfirm()
        {
            var mail = new RecordingEmailService();
            await using var host = await CreateEmailChangeHostAsync(mail);
            var user = await host.CreateUserAsync("User");
            using (await RequestEmailChangeAsync(host, await host.LoginAsync(user), $"locked-{Guid.NewGuid():N}@example.test"))
            {
            }

            var link = ReadConfirmationLink(mail.Messages.Single().Body);
            await host.LockOutAsync(user);

            using var confirmed = await ConfirmEmailChangeAsync(host, link);

            Assert.Equal(HttpStatusCode.BadRequest, confirmed.StatusCode);
            Assert.Equal(user.Email, (await ReadUserAsync(user.Id)).Email);
        }

        [Fact]
        public async Task ChangeEmail_Request_IsRefusedInDemoMode()
        {
            var mail = new RecordingEmailService();
            await using var host = await CreateEmailChangeHostAsync(mail, demoEnabled: true);
            var (credential, demoUser) = await SessionObservationHttpTests.StartDemoAsync(host, "User");
            var session = await host.LoginAsync(demoUser, credential);
            using var request = new HttpRequestMessage(HttpMethod.Post, RequestEmailChangePath)
            {
                Content = JsonContent.Create(new RequestEmailChange { NewEmail = $"demo-{Guid.NewGuid():N}@example.test", CurrentPassword = IdentityHttpHost.Password }),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
            request.Headers.Add("X-BlazorShop-Demo-Session", credential);

            using var response = await host.SendRawAsync(request);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("demo", (await response.Content.ReadFromJsonAsync<ServiceResponse>())!.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(mail.Messages);
        }

        [Fact]
        public async Task ChangeEmail_Request_IsUnavailableWhileEmailDeliveryIsDisabled()
        {
            var mail = new RecordingEmailService();
            await using var host = await CreateEmailChangeHostAsync(mail, emailEnabled: false);
            var user = await host.CreateUserAsync("User");

            using var response = await RequestEmailChangeAsync(host, await host.LoginAsync(user), $"disabled-{Guid.NewGuid():N}@example.test");

            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Empty(mail.Messages);
        }

        private Task<IdentityHttpHost> CreateEmailChangeHostAsync(RecordingEmailService mail, bool emailEnabled = true, bool demoEnabled = false) =>
            IdentityHttpHost.CreateAsync(database.ConnectionString, demoEnabled: demoEnabled, configureServices: services =>
            {
                services.Configure<EmailSettings>(options => options.Enabled = emailEnabled);
                services.Configure<RegistrationConfirmationOptions>(options => options.WorkerEnabled = false);
                services.AddKeyedSingleton<IEmailService>(EmailChangeService.EmailServiceKey, mail);
            });

        private static Task<HttpResponseMessage> RequestEmailChangeAsync(
            IdentityHttpHost host,
            Session session,
            string newEmail,
            string password = IdentityHttpHost.Password) =>
            host.SendAsync(HttpMethod.Post, RequestEmailChangePath, session,
                new RequestEmailChange { NewEmail = newEmail, CurrentPassword = password });

        private static Task<HttpResponseMessage> ConfirmEmailChangeAsync(IdentityHttpHost host, ConfirmationLink link) =>
            host.SendRawAsync(new HttpRequestMessage(HttpMethod.Post, ConfirmEmailChangePath)
            {
                Content = JsonContent.Create(new ConfirmEmailChange { UserId = link.UserId, NewEmail = link.Email, Token = link.Token }),
            });

        private async Task<AppUser> ReadUserAsync(string userId)
        {
            await using var context = database.CreateContext();
            return await context.Users.AsNoTracking().SingleAsync(user => user.Id == userId);
        }

        // Waits until a statement of this database is blocked on a lock (the confirmation
        // waiting for the uncommitted claimant's unique index entry).
        private async Task WaitForLockWaitAsync()
        {
            await using var observer = database.CreateContext();
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (DateTime.UtcNow < deadline)
            {
                var waiting = await observer.Database
                    .SqlQueryRaw<int>("SELECT COUNT(*)::int AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'")
                    .SingleAsync();
                if (waiting > 0)
                {
                    return;
                }

                await Task.Delay(25);
            }

            throw new TimeoutException("The confirmation never blocked on the claimant's unique index entry.");
        }

        private static async Task CreateUserWithEmailAsync(IdentityHttpHost host, string email)
        {
            await using var scope = host.Services.CreateAsyncScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var created = await users.CreateAsync(
                new AppUser { UserName = email, Email = email, EmailConfirmed = true, FullName = "Address claimant" },
                IdentityHttpHost.Password);
            Assert.True(created.Succeeded);
        }

        private static ConfirmationLink ReadConfirmationLink(string body)
        {
            const string marker = "href=\"";
            var start = body.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
            var url = WebUtility.HtmlDecode(body[start..body.IndexOf('"', start)]);
            var values = url[(url.IndexOf('#') + 1)..]
                .Split('&')
                .Select(pair => pair.Split('=', 2))
                .ToDictionary(pair => pair[0], pair => Uri.UnescapeDataString(pair[1]));
            return new ConfirmationLink(url, values["userId"], values["email"], values["token"]);
        }

        private sealed record ConfirmationLink(string Url, string UserId, string Email, string Token);

        private sealed record SentEmail(string To, string Subject, string Body);

        private sealed class RecordingEmailService : IEmailService
        {
            private readonly ConcurrentQueue<SentEmail> _messages = new();

            public IReadOnlyList<SentEmail> Messages => _messages.ToArray();

            public Task SendEmailAsync(string to, string subject, string body)
            {
                _messages.Enqueue(new SentEmail(to, subject, body));
                return Task.CompletedTask;
            }
        }
    }
}
