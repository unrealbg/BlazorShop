namespace BlazorShop.Tests.Infrastructure.Authentication
{
    using System.Security.Claims;

    using BlazorShop.Application.Services.Contracts.Demo;
    using BlazorShop.Domain.Entities.Identity;
    using BlazorShop.Infrastructure.Authentication;
    using BlazorShop.Infrastructure.Data;

    using Microsoft.AspNetCore.Identity;
    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.Caching.Memory;
    using Microsoft.Extensions.Options;

    using Xunit;

    public sealed class AccessTokenValidationTests
    {
        [Fact]
        public void Cache_DemoAndNormalScopes_NeverReadOrEvictEachOther()
        {
            var demo = new FakeDemoContext();
            var cache = new AccessTokenValidationCache(new MemoryCache(new MemoryCacheOptions()), demo);
            var normalState = State("normal-stamp");
            var demoState = State("demo-stamp");
            var readAt = DateTimeOffset.UtcNow;

            cache.Set("user-1", string.Empty, normalState, readAt);
            cache.Set("user-1", "demo-session", demoState, readAt);

            Assert.True(cache.TryGet("user-1", string.Empty, out var normal));
            Assert.Same(normalState, normal);
            Assert.True(cache.TryGet("user-1", "demo-session", out var isolated));
            Assert.Same(demoState, isolated);

            // An eviction inside the demo request only touches the demo workspace entry.
            demo.SessionId = "demo-session";
            cache.Evict("user-1");
            Assert.False(cache.TryGet("user-1", "demo-session", out _));
            Assert.True(cache.TryGet("user-1", string.Empty, out _));

            // An eviction outside a demo request only touches the normal store entry.
            demo.SessionId = null;
            cache.Set("user-1", "demo-session", demoState, DateTimeOffset.UtcNow.AddSeconds(1));
            cache.Evict("user-1");
            Assert.False(cache.TryGet("user-1", string.Empty, out _));
            Assert.True(cache.TryGet("user-1", "demo-session", out _));
        }

        [Fact]
        public void Cache_ReadStartedBeforeEviction_IsNotCached()
        {
            var cache = new AccessTokenValidationCache(new MemoryCache(new MemoryCacheOptions()), new FakeDemoContext());
            var readStartedBeforeCommit = DateTimeOffset.UtcNow.AddMilliseconds(-50);

            cache.Evict("user-1", string.Empty);
            cache.Set("user-1", string.Empty, State("pre-change-stamp"), readStartedBeforeCommit);

            Assert.False(cache.TryGet("user-1", string.Empty, out _));
            cache.Set("user-1", string.Empty, State("post-change-stamp"), DateTimeOffset.UtcNow.AddMilliseconds(50));
            Assert.True(cache.TryGet("user-1", string.Empty, out _));
        }

        [Fact]
        public async Task Validator_AcceptsCurrentStamp_AndServesCacheUntilEvicted()
        {
            await using var harness = await Harness.CreateAsync();
            var token = harness.Principal();

            Assert.Null(await harness.Validator.ValidateAsync(token));

            await harness.RotateStampAsync();
            // Within the cache lifetime this instance still accepts the token until it is evicted.
            Assert.Null(await harness.Validator.ValidateAsync(token));
            harness.Cache.Evict(harness.UserId, string.Empty);
            Assert.NotNull(await harness.Validator.ValidateAsync(token));
            Assert.Null(await harness.Validator.ValidateAsync(harness.Principal()));
        }

        [Theory]
        [InlineData("missing-stamp-claim")]
        [InlineData("missing-user-claim")]
        [InlineData("mismatched-stamp")]
        [InlineData("unknown-user")]
        [InlineData("locked-out")]
        [InlineData("unconfirmed-when-required")]
        public async Task Validator_RejectsIneligibleTokens(string scenario)
        {
            await using var harness = await Harness.CreateAsync(requireConfirmedEmail: true);
            var principal = scenario switch
            {
                "missing-stamp-claim" => harness.Principal(includeStamp: false),
                "missing-user-claim" => harness.Principal(includeUser: false),
                "mismatched-stamp" => harness.Principal(stampHash: SecurityStampHash.Compute("another-stamp")),
                "unknown-user" => harness.Principal(userId: "unknown-user"),
                _ => harness.Principal(),
            };
            if (scenario == "locked-out") await harness.UpdateUserAsync(user => { user.LockoutEnabled = true; user.LockoutEnd = DateTimeOffset.UtcNow.AddMinutes(5); });
            if (scenario == "unconfirmed-when-required") await harness.UpdateUserAsync(user => user.EmailConfirmed = false);

            Assert.NotNull(await harness.Validator.ValidateAsync(principal));
        }

        [Fact]
        public async Task Validator_AllowsUnconfirmedAccount_WhenConfirmationIsNotRequired_AndExpiredLockout()
        {
            await using var harness = await Harness.CreateAsync(requireConfirmedEmail: false);
            await harness.UpdateUserAsync(user =>
            {
                user.EmailConfirmed = false;
                user.LockoutEnabled = true;
                user.LockoutEnd = DateTimeOffset.UtcNow.AddMinutes(-1);
            });

            Assert.Null(await harness.Validator.ValidateAsync(harness.Principal()));
        }

        private static AccessTokenAccountState State(string stamp) =>
            new(SecurityStampHash.Compute(stamp), false, null, true);

        private sealed class FakeDemoContext : IDemoRequestContext
        {
            public string? SessionId { get; set; }

            public bool IsDemo => SessionId is not null;

            public void EndAfterRequest()
            {
            }
        }

        private sealed class Harness : IAsyncDisposable
        {
            private readonly AppDbContext _db;

            private Harness(AppDbContext db, AccessTokenValidationCache cache, AccessTokenValidator validator)
            {
                _db = db;
                Cache = cache;
                Validator = validator;
            }

            public string UserId { get; } = "user-1";

            public AccessTokenValidationCache Cache { get; }

            public AccessTokenValidator Validator { get; }

            public static async Task<Harness> CreateAsync(bool requireConfirmedEmail = true)
            {
                var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                    .UseInMemoryDatabase($"access-token-validation-{Guid.NewGuid():N}").Options);
                db.Users.Add(new AppUser
                {
                    Id = "user-1",
                    UserName = "user@example.test",
                    Email = "user@example.test",
                    EmailConfirmed = true,
                    SecurityStamp = Guid.NewGuid().ToString("N"),
                });
                await db.SaveChangesAsync();
                var cache = new AccessTokenValidationCache(new MemoryCache(new MemoryCacheOptions()), new FakeDemoContext());
                var identity = Options.Create(new IdentityOptions());
                identity.Value.SignIn.RequireConfirmedEmail = requireConfirmedEmail;
                return new Harness(db, cache, new AccessTokenValidator(db, cache, identity));
            }

            public ClaimsPrincipal Principal(bool includeStamp = true, bool includeUser = true, string? userId = null, string? stampHash = null)
            {
                var claims = new List<Claim>();
                if (includeUser) claims.Add(new Claim(ClaimTypes.NameIdentifier, userId ?? UserId));
                if (includeStamp)
                {
                    var stamp = _db.Users.AsNoTracking().Single(user => user.Id == UserId).SecurityStamp;
                    claims.Add(new Claim(SecurityStampHash.ClaimType, stampHash ?? SecurityStampHash.Compute(stamp)));
                }

                return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
            }

            public Task RotateStampAsync() => UpdateUserAsync(user => user.SecurityStamp = Guid.NewGuid().ToString("N"));

            public async Task UpdateUserAsync(Action<AppUser> change)
            {
                var user = await _db.Users.SingleAsync(item => item.Id == UserId);
                change(user);
                await _db.SaveChangesAsync();
                _db.ChangeTracker.Clear();
            }

            public ValueTask DisposeAsync() => _db.DisposeAsync();
        }
    }
}
