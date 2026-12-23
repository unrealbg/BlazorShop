namespace BlazorShop.Tests.Infrastructure.Repositories
{
    using BlazorShop.Domain.Entities.Identity;
    using BlazorShop.Domain.Contracts.Authentication;
    using BlazorShop.Infrastructure.Data;
    using BlazorShop.Infrastructure.Repositories.Authentication;

    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.Configuration;

    using Xunit;
    using Moq;

    public class AppTokenManagerTests
    {
        [Fact]
        public async Task AddRefreshTokenAsync_StoresOnlyTheHash_AndLooksTokensUpByRawValue()
        {
            await using var context = CreateContext();
            var manager = CreateManager(context);
            await SeedUserAsync(context, "user-1");

            var rawRefreshToken = manager.GetReFreshToken();
            var refreshToken = manager.CreateRefreshToken("user-1", rawRefreshToken, "127.0.0.1", "tests");

            await manager.AddRefreshTokenAsync(refreshToken);

            var storedRefreshToken = await context.RefreshTokens.SingleAsync();

            Assert.NotEqual(rawRefreshToken, storedRefreshToken.TokenHash);
            var found = await manager.GetRefreshTokenAsync(rawRefreshToken);
            Assert.NotNull(found);
            Assert.True(manager.IsRefreshTokenActive(found));
            Assert.Null(await manager.GetRefreshTokenAsync("different-token"));
        }

        private static AppDbContext CreateContext()
        {
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase($"refresh-token-tests-{Guid.NewGuid()}")
                .Options;

            return new AppDbContext(options);
        }

        private static AppTokenManager CreateManager(AppDbContext context)
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["JWT:Audience"] = "test-audience",
                    ["JWT:Issuer"] = "test-issuer",
                    ["JWT:Key"] = "abcdefghijklmnopqrstuvwxyz123456",
                    ["Runtime:Security:RefreshTokenLifetimeDays"] = "14"
                })
                .Build();

            var users = new Mock<IAppUserManager>();
            users.Setup(manager => manager.CanRefreshSignInAsync(It.IsAny<AppUser>())).ReturnsAsync(true);
            return new AppTokenManager(context, configuration, users.Object);
        }

        private static async Task SeedUserAsync(AppDbContext context, string userId)
        {
            context.Users.Add(new AppUser
            {
                Id = userId,
                UserName = $"{userId}@example.com",
                Email = $"{userId}@example.com",
                NormalizedUserName = $"{userId}@EXAMPLE.COM",
                NormalizedEmail = $"{userId}@EXAMPLE.COM",
                SecurityStamp = Guid.NewGuid().ToString("N")
            });

            await context.SaveChangesAsync();
        }
    }
}
