namespace BlazorShop.Tests.Infrastructure.Services.Admin
{
    using BlazorShop.Application.DTOs;
    using BlazorShop.Application.DTOs.Admin.Audit;
    using BlazorShop.Application.DTOs.Admin.Users;
    using BlazorShop.Application.Services.Contracts.Admin;
    using BlazorShop.Application.Services.Contracts.Authentication;
    using BlazorShop.Domain.Entities.Identity;
    using BlazorShop.Domain.Contracts.Authentication;
    using BlazorShop.Infrastructure.Data;
    using BlazorShop.Infrastructure.Services.Admin;

    using Microsoft.AspNetCore.Identity;
    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.DependencyInjection;

    using Moq;

    using Xunit;

    public class AdminUserServiceTests
    {
        [Fact]
        public async Task UpdateRolesAsync_CannotRemoveLastAdmin()
        {
            await using var fixture = await IdentityFixture.CreateAsync();
            var admin = await fixture.CreateUserAsync("admin-1", "admin@example.com", "Admin");

            var result = await fixture.Service.UpdateRolesAsync(admin.Id, new UpdateUserRolesDto { Roles = ["User"] }, "other-admin");

            Assert.False(result.Success);
            Assert.Equal(ServiceResponseType.Conflict, result.ResponseType);
            Assert.Contains("last Admin", result.Message);
        }

        [Fact]
        public async Task LockAsync_CannotLockSelf()
        {
            await using var fixture = await IdentityFixture.CreateAsync();
            var admin = await fixture.CreateUserAsync("admin-1", "admin@example.com", "Admin");

            var result = await fixture.Service.LockAsync(admin.Id, new UserLockRequestDto(), admin.Id);

            Assert.False(result.Success);
            Assert.Equal(ServiceResponseType.Conflict, result.ResponseType);
            Assert.Contains("own account", result.Message);
        }

        [Fact]
        public async Task UpdateRolesAsync_RejectsUnknownRoles()
        {
            await using var fixture = await IdentityFixture.CreateAsync();
            var user = await fixture.CreateUserAsync("user-1", "user@example.com", "User");

            var result = await fixture.Service.UpdateRolesAsync(user.Id, new UpdateUserRolesDto { Roles = ["Manager"] }, "admin-1");

            Assert.False(result.Success);
            Assert.Equal(ServiceResponseType.ValidationError, result.ResponseType);
            Assert.Contains("does not exist", result.Message);
        }

        [Theory]
        [InlineData("lock")]
        [InlineData("deactivate")]
        [InlineData("roles")]
        [InlineData("require-password-change")]
        public async Task SessionEndingActions_RotateStamp_RevokeRefreshTokens_AndEvictValidationCache(string action)
        {
            await using var fixture = await IdentityFixture.CreateAsync();
            await fixture.CreateUserAsync("admin-1", "admin@example.com", "Admin");
            var user = await fixture.CreateUserAsync("user-1", "user@example.com", "User");
            var stampBefore = user.SecurityStamp;

            var result = action switch
            {
                "lock" => await fixture.Service.LockAsync(user.Id, new UserLockRequestDto(), "admin-1"),
                "deactivate" => await fixture.Service.DeactivateAsync(user.Id, "admin-1"),
                "roles" => await fixture.Service.UpdateRolesAsync(user.Id, new UpdateUserRolesDto { Roles = ["Admin"] }, "admin-1"),
                _ => await fixture.Service.RequirePasswordChangeAsync(user.Id),
            };

            Assert.True(result.Success, result.Message);
            var stored = await fixture.UserManager.FindByIdAsync(user.Id);
            Assert.NotNull(stored);
            Assert.NotEqual(stampBefore, stored.SecurityStamp);
            fixture.TokenManager.Verify(manager => manager.RevokeUserRefreshTokensAsync(user.Id), Times.Once);
            fixture.ValidationCache.Verify(cache => cache.Evict(user.Id, null), Times.Once);
            if (action is "require-password-change" or "deactivate")
            {
                Assert.True(stored.RequirePasswordChange);
            }
        }

        [Fact]
        public async Task UnlockAsync_EvictsCachedLockedState_WithoutEndingSessions()
        {
            await using var fixture = await IdentityFixture.CreateAsync();
            var user = await fixture.CreateUserAsync("user-1", "user@example.com", "User");
            await fixture.UserManager.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddDays(1));
            var stampBefore = (await fixture.UserManager.FindByIdAsync(user.Id))!.SecurityStamp;

            var result = await fixture.Service.UnlockAsync(user.Id);

            Assert.True(result.Success, result.Message);
            Assert.Equal(stampBefore, (await fixture.UserManager.FindByIdAsync(user.Id))!.SecurityStamp);
            fixture.ValidationCache.Verify(cache => cache.Evict(user.Id, null), Times.Once);
            fixture.TokenManager.Verify(manager => manager.RevokeUserRefreshTokensAsync(It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task UpdateRolesAsync_WithUnchangedRoles_KeepsSessions()
        {
            await using var fixture = await IdentityFixture.CreateAsync();
            var user = await fixture.CreateUserAsync("user-1", "user@example.com", "User");
            var stampBefore = user.SecurityStamp;

            var result = await fixture.Service.UpdateRolesAsync(user.Id, new UpdateUserRolesDto { Roles = ["User"] }, "admin-1");

            Assert.True(result.Success, result.Message);
            Assert.Equal(stampBefore, (await fixture.UserManager.FindByIdAsync(user.Id))!.SecurityStamp);
            fixture.TokenManager.Verify(manager => manager.RevokeUserRefreshTokensAsync(It.IsAny<string>()), Times.Never);
            fixture.ValidationCache.Verify(cache => cache.Evict(It.IsAny<string>(), It.IsAny<string?>()), Times.Never);
        }

        [Fact]
        public async Task GetUsersAsync_SearchesFiltersAndPaginates()
        {
            await using var fixture = await IdentityFixture.CreateAsync();
            await fixture.CreateUserAsync("admin-1", "admin@example.com", "Admin", "Main Admin");
            await fixture.CreateUserAsync("user-1", "customer@example.com", "User", "Customer One");
            var locked = await fixture.CreateUserAsync("user-2", "locked@example.com", "User", "Locked Customer");
            await fixture.UserManager.SetLockoutEndDateAsync(locked, DateTimeOffset.UtcNow.AddDays(2));

            var result = await fixture.Service.GetUsersAsync(new AdminUserQueryDto
            {
                SearchTerm = "locked",
                Role = "User",
                Locked = true,
                PageNumber = 1,
                PageSize = 10,
            });

            Assert.Single(result.Items);
            Assert.Equal("locked@example.com", result.Items[0].Email);
            Assert.True(result.Items[0].IsLocked);
        }

        [Theory]
        [InlineData("roles")]
        [InlineData("lock")]
        [InlineData("deactivate")]
        public async Task AdminRemovingActions_RefuseLastActiveAdmin_WhenTheOnlyOtherAdminIsLocked(string action)
        {
            await using var fixture = await IdentityFixture.CreateAsync();
            var target = await fixture.CreateUserAsync("admin-1", "admin1@example.com", "Admin");
            var locked = await fixture.CreateUserAsync("admin-2", "admin2@example.com", "Admin");
            Assert.True((await fixture.UserManager.SetLockoutEndDateAsync(locked, DateTimeOffset.UtcNow.AddDays(1))).Succeeded);

            var result = await RunAdminRemovingActionAsync(fixture, action, target.Id);

            Assert.False(result.Success);
            Assert.Equal(ServiceResponseType.Conflict, result.ResponseType);
            Assert.Contains("last Admin", result.Message);
            await AssertStillActiveAdminAsync(fixture, target.Id);
            fixture.TokenManager.Verify(manager => manager.RevokeUserRefreshTokensAsync(It.IsAny<string>()), Times.Never);
            fixture.ValidationCache.Verify(cache => cache.Evict(It.IsAny<string>(), It.IsAny<string?>()), Times.Never);
        }

        [Theory]
        [InlineData("lock")]
        [InlineData("deactivate")]
        [InlineData("roles")]
        public async Task AdminRemovingActions_RefuseLastActiveAdmin_WhenNoOtherAdminExists(string action)
        {
            await using var fixture = await IdentityFixture.CreateAsync();
            var target = await fixture.CreateUserAsync("admin-1", "admin1@example.com", "Admin");
            await fixture.CreateUserAsync("user-1", "user@example.com", "User");

            var result = await RunAdminRemovingActionAsync(fixture, action, target.Id);

            Assert.False(result.Success);
            Assert.Equal(ServiceResponseType.Conflict, result.ResponseType);
            Assert.Contains("last Admin", result.Message);
            await AssertStillActiveAdminAsync(fixture, target.Id);
        }

        [Theory]
        [InlineData("roles", "unlocked")]
        [InlineData("lock", "unlocked")]
        [InlineData("deactivate", "unlocked")]
        [InlineData("roles", "lockout-expired")]
        [InlineData("lock", "lockout-expired")]
        [InlineData("deactivate", "lockout-expired")]
        [InlineData("roles", "lockout-disabled")]
        [InlineData("lock", "lockout-disabled")]
        [InlineData("deactivate", "lockout-disabled")]
        public async Task AdminRemovingActions_Succeed_WhenAnotherActiveAdminExists(string action, string otherAdminState)
        {
            await using var fixture = await IdentityFixture.CreateAsync();
            var target = await fixture.CreateUserAsync("admin-1", "admin1@example.com", "Admin");
            var other = await fixture.CreateUserAsync("admin-2", "admin2@example.com", "Admin");
            if (otherAdminState == "lockout-expired")
            {
                other.LockoutEnd = DateTimeOffset.UtcNow.AddMinutes(-1);
            }
            else if (otherAdminState == "lockout-disabled")
            {
                // Identity ignores a lockout end while lockout is disabled for the account.
                other.LockoutEnabled = false;
                other.LockoutEnd = DateTimeOffset.UtcNow.AddDays(1);
            }

            Assert.True((await fixture.UserManager.UpdateAsync(other)).Succeeded);
            Assert.False(await fixture.UserManager.IsLockedOutAsync(other));

            var result = await RunAdminRemovingActionAsync(fixture, action, target.Id);

            Assert.True(result.Success, result.Message);
            var stored = await fixture.UserManager.FindByIdAsync(target.Id);
            Assert.NotNull(stored);
            if (action == "roles")
            {
                Assert.False(await fixture.UserManager.IsInRoleAsync(stored, "Admin"));
            }
            else
            {
                Assert.True(await fixture.UserManager.IsLockedOutAsync(stored));
            }

            fixture.TokenManager.Verify(manager => manager.RevokeUserRefreshTokensAsync(target.Id), Times.Once);
            fixture.ValidationCache.Verify(cache => cache.Evict(target.Id, null), Times.Once);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task LockAsync_CountsAnUnconfirmedAdminAsActive_OnlyWhenSignInDoesNotRequireConfirmation(bool requireConfirmedEmail)
        {
            await using var fixture = await IdentityFixture.CreateAsync(options => options.SignIn.RequireConfirmedEmail = requireConfirmedEmail);
            var target = await fixture.CreateUserAsync("admin-1", "admin1@example.com", "Admin");
            await fixture.CreateUserAsync("admin-2", "admin2@example.com", "Admin", confirmed: false);

            var result = await fixture.Service.LockAsync(target.Id, new UserLockRequestDto(), "caller-admin");

            Assert.Equal(!requireConfirmedEmail, result.Success);
            if (requireConfirmedEmail)
            {
                Assert.Equal(ServiceResponseType.Conflict, result.ResponseType);
                Assert.Equal("Cannot lock the last Admin account.", result.Message);
            }
        }

        [Fact]
        public async Task LockAsync_ValidatesLockoutEnd_BeforeTheLastAdminGuard()
        {
            await using var fixture = await IdentityFixture.CreateAsync();
            var target = await fixture.CreateUserAsync("admin-1", "admin1@example.com", "Admin");

            var result = await fixture.Service.LockAsync(
                target.Id,
                new UserLockRequestDto { LockoutEnd = DateTimeOffset.UtcNow.AddMinutes(-1) },
                "caller-admin");

            Assert.False(result.Success);
            Assert.Equal(ServiceResponseType.ValidationError, result.ResponseType);
        }

        private static Task<ServiceResponse<AdminUserDetailsDto>> RunAdminRemovingActionAsync(IdentityFixture fixture, string action, string targetId)
        {
            // The caller is an admin whose own account is not part of the store under test.
            const string caller = "caller-admin";
            return action switch
            {
                "roles" => fixture.Service.UpdateRolesAsync(targetId, new UpdateUserRolesDto { Roles = ["User"] }, caller),
                "lock" => fixture.Service.LockAsync(targetId, new UserLockRequestDto(), caller),
                "deactivate" => fixture.Service.DeactivateAsync(targetId, caller),
                _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
            };
        }

        private static async Task AssertStillActiveAdminAsync(IdentityFixture fixture, string userId)
        {
            var stored = await fixture.UserManager.FindByIdAsync(userId);
            Assert.NotNull(stored);
            Assert.True(await fixture.UserManager.IsInRoleAsync(stored, "Admin"));
            Assert.False(await fixture.UserManager.IsLockedOutAsync(stored));
            Assert.False(stored.RequirePasswordChange);
        }

        private sealed class IdentityFixture : IAsyncDisposable
        {
            private readonly ServiceProvider _provider;

            private IdentityFixture(ServiceProvider provider, AdminUserService service, UserManager<AppUser> userManager,
                Mock<IAppTokenManager> tokenManager, Mock<IAccessTokenValidationCache> validationCache)
            {
                _provider = provider;
                Service = service;
                UserManager = userManager;
                TokenManager = tokenManager;
                ValidationCache = validationCache;
            }

            public AdminUserService Service { get; }

            public Mock<IAppTokenManager> TokenManager { get; }

            public Mock<IAccessTokenValidationCache> ValidationCache { get; }

            public UserManager<AppUser> UserManager { get; }

            public static async Task<IdentityFixture> CreateAsync(Action<IdentityOptions>? configureIdentity = null)
            {
                var services = new ServiceCollection();
                services.AddLogging();
                services.AddDbContext<AppDbContext>(options => options.UseInMemoryDatabase($"admin-users-{Guid.NewGuid()}"));
                services.AddIdentityCore<AppUser>(options => configureIdentity?.Invoke(options))
                    .AddRoles<IdentityRole>()
                    .AddEntityFrameworkStores<AppDbContext>();

                var provider = services.BuildServiceProvider();
                var context = provider.GetRequiredService<AppDbContext>();
                await context.Database.EnsureCreatedAsync();

                var roleManager = provider.GetRequiredService<RoleManager<IdentityRole>>();
                foreach (var role in new[] { "Admin", "User" })
                {
                    if (await roleManager.FindByNameAsync(role) is null)
                    {
                        await roleManager.CreateAsync(new IdentityRole(role));
                    }
                }

                var audit = new Mock<IAdminAuditService>();
                audit.Setup(service => service.LogAsync(It.IsAny<CreateAdminAuditLogDto>()))
                    .ReturnsAsync(new ServiceResponse<AdminAuditLogDto>(true)
                    {
                        Payload = new AdminAuditLogDto { Id = Guid.NewGuid() },
                        ResponseType = ServiceResponseType.Success,
                    });

                var tokenManager = new Mock<IAppTokenManager>();
                var validationCache = new Mock<IAccessTokenValidationCache>();
                var service = new AdminUserService(
                    provider.GetRequiredService<UserManager<AppUser>>(),
                    roleManager,
                    context,
                    audit.Object,
                    tokenManager.Object,
                    validationCache.Object);

                return new IdentityFixture(provider, service, provider.GetRequiredService<UserManager<AppUser>>(),
                    tokenManager, validationCache);
            }

            public async Task<AppUser> CreateUserAsync(string id, string email, string role, string fullName = "", bool confirmed = true)
            {
                var user = new AppUser
                {
                    Id = id,
                    UserName = email,
                    Email = email,
                    FullName = fullName,
                    EmailConfirmed = confirmed,
                    CreatedOn = DateTime.UtcNow,
                };

                var createResult = await UserManager.CreateAsync(user);
                Assert.True(createResult.Succeeded, string.Join(" ", createResult.Errors.Select(error => error.Description)));
                var roleResult = await UserManager.AddToRoleAsync(user, role);
                Assert.True(roleResult.Succeeded, string.Join(" ", roleResult.Errors.Select(error => error.Description)));
                return user;
            }

            public async ValueTask DisposeAsync()
            {
                await _provider.DisposeAsync();
            }
        }
    }
}
