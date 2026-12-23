namespace BlazorShop.Tests.Infrastructure.PostgreSql
{
    using System.Data.Common;
    using System.Net;
    using System.Net.Http.Json;

    using BlazorShop.Application.DTOs;
    using BlazorShop.Application.DTOs.Admin.Users;
    using BlazorShop.Domain.Entities.Identity;
    using BlazorShop.Infrastructure.Services.Admin;

    using Microsoft.AspNetCore.Identity;
    using Microsoft.EntityFrameworkCore;
    using Microsoft.EntityFrameworkCore.Diagnostics;
    using Microsoft.Extensions.DependencyInjection;

    using Xunit;

    using static RefreshEligibilityHttpTests;

    // Last-admin guard (P1-8) through the real API, Identity and PostgreSQL. Kept in this class so
    // the CI PostgreSQL 16 filter runs these tests too.
    public sealed partial class CheckoutIdempotencyPostgreSqlTests
    {
        [Theory]
        [InlineData("lock")]
        [InlineData("roles")]
        [InlineData("deactivate")]
        public async Task LastAdminGuard_TwoActiveAdminsRemovingEachOtherConcurrently_ExactlyOneSucceeds(string action)
        {
            await LockEveryExistingAdminAsync();
            var barrier = new LastAdminGuardBarrier();
            await using var api = await IdentityHttpHost.CreateAsync(_database.ConnectionString, barrier);
            await api.CreateUserAsync("User");
            var first = await api.CreateUserAsync("Admin");
            var second = await api.CreateUserAsync("Admin");
            var firstSession = await api.LoginAsync(first);
            var secondSession = await api.LoginAsync(second);

            var responses = await Task.WhenAll(
                RemoveAdminAsync(api, firstSession, second.Id, action),
                RemoveAdminAsync(api, secondSession, first.Id, action));

            try
            {
                Assert.Equal(
                    [HttpStatusCode.OK, HttpStatusCode.Conflict],
                    responses.Select(response => response.StatusCode).Order().ToArray());
                // Both requests reached the guard: the refusal came from it, not from authentication.
                Assert.Equal(2, barrier.GuardReads);
                var refused = responses.Single(response => response.StatusCode == HttpStatusCode.Conflict);
                var body = await refused.Content.ReadFromJsonAsync<ServiceResponse<AdminUserDetailsDto>>();
                Assert.Contains("last Admin", body!.Message);

                var winnerIndex = Array.FindIndex(responses, response => response.StatusCode == HttpStatusCode.OK);
                var (survivor, removed) = winnerIndex == 0 ? (first, second) : (second, first);
                Assert.True(await IsActiveAdminAsync(api, survivor.Id));
                Assert.False(await IsActiveAdminAsync(api, removed.Id));
                // Revocation runs after the guarded commit, in its own transaction.
                await api.AssertAllRevokedAsync(removed);

                await using var context = _database.CreateContext();
                Assert.Equal(1, await context.AdminAuditLogs.CountAsync(log =>
                    log.Action == AuditActionFor(action) && (log.EntityId == first.Id || log.EntityId == second.Id)));
            }
            finally
            {
                foreach (var response in responses)
                {
                    response.Dispose();
                }
            }
        }

        private static Task<HttpResponseMessage> RemoveAdminAsync(IdentityHttpHost api, Session caller, string targetId, string action)
        {
            return action switch
            {
                "lock" => api.AdminAsync(caller, targetId, "lock", new UserLockRequestDto()),
                "roles" => api.SendAsync(HttpMethod.Put, $"/api/admin/users/{targetId}/roles", caller, new UpdateUserRolesDto { Roles = ["User"] }),
                "deactivate" => api.SendAsync(HttpMethod.Delete, $"/api/admin/users/{targetId}", caller),
                _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
            };
        }

        private static string AuditActionFor(string action) => action switch
        {
            "lock" => "AdminUser.Locked",
            "roles" => "AdminUser.RolesUpdated",
            _ => "AdminUser.Deactivated",
        };

        private static async Task<bool> IsActiveAdminAsync(IdentityHttpHost api, string userId)
        {
            await using var scope = api.Services.CreateAsyncScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var user = await users.FindByIdAsync(userId);
            Assert.NotNull(user);
            return await users.IsInRoleAsync(user, "Admin") && !await users.IsLockedOutAsync(user);
        }

        // Admins left by other tests share this database. Locked, they no longer count as active,
        // so the two admins of a test are the only active ones.
        private async Task LockEveryExistingAdminAsync()
        {
            await using var context = _database.CreateContext();
            await context.Database.ExecuteSqlRawAsync("""
                UPDATE "AspNetUsers" SET "LockoutEnabled" = TRUE, "LockoutEnd" = now() + interval '100 years'
                WHERE "Id" IN (
                    SELECT user_role."UserId"
                    FROM "AspNetUserRoles" AS user_role
                    JOIN "AspNetRoles" AS role ON role."Id" = user_role."RoleId"
                    WHERE role."NormalizedName" = 'ADMIN');
                """);
        }

        // Holds each request right after its guard read until the other request has read too (the
        // guard is not serialized: both would pass it) or has asked for the advisory lock (the
        // guard is serialized: it waits until this request commits). Either way both requests are
        // past authentication before either one writes.
        private sealed class LastAdminGuardBarrier : DbCommandInterceptor
        {
            private readonly TaskCompletionSource _bothRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly TaskCompletionSource _bothRequestedLock = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private int _guardReads;
            private int _lockRequests;

            public int GuardReads => Volatile.Read(ref _guardReads);

            public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
                DbCommand command,
                CommandEventData eventData,
                InterceptionResult<int> result,
                CancellationToken cancellationToken = default)
            {
                if (command.CommandText.Contains("pg_advisory_xact_lock", StringComparison.Ordinal)
                    && Interlocked.Increment(ref _lockRequests) == 2)
                {
                    _bothRequestedLock.TrySetResult();
                }

                return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
            }

            public override async ValueTask<DbDataReader> ReaderExecutedAsync(
                DbCommand command,
                CommandExecutedEventData eventData,
                DbDataReader result,
                CancellationToken cancellationToken = default)
            {
                if (command.CommandText.Contains(AdminUserService.LastAdminGuardQueryTag, StringComparison.Ordinal))
                {
                    if (Interlocked.Increment(ref _guardReads) == 2)
                    {
                        _bothRead.TrySetResult();
                    }

                    await Task.WhenAny(
                        _bothRead.Task,
                        _bothRequestedLock.Task.ContinueWith(_ => Task.Delay(100), TaskScheduler.Default).Unwrap(),
                        Task.Delay(TimeSpan.FromSeconds(10), cancellationToken));
                }

                return result;
            }
        }
    }
}
