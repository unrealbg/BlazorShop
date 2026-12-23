namespace BlazorShop.Infrastructure.Authentication
{
    using BlazorShop.Application.Services.Contracts.Authentication;
    using BlazorShop.Application.Services.Contracts.Demo;

    using Microsoft.Extensions.Caching.Memory;

    /// <summary>Account state needed to accept an access JWT.</summary>
    public sealed record AccessTokenAccountState(
        string SecurityStampHash,
        bool LockoutEnabled,
        DateTimeOffset? LockoutEnd,
        bool EmailConfirmed)
    {
        public bool IsLockedOut(DateTimeOffset now) => LockoutEnabled && LockoutEnd > now;
    }

    /// <summary>
    /// Singleton, per-instance cache of <see cref="AccessTokenAccountState"/>. Entries live for
    /// <see cref="EntryLifetime"/> and are keyed by (demo session, user) so an isolated demo
    /// workspace and the normal store can never read or evict each other's entries.
    /// </summary>
    public sealed class AccessTokenValidationCache : IAccessTokenValidationCache
    {
        public static readonly TimeSpan EntryLifetime = TimeSpan.FromSeconds(30);

        private readonly IMemoryCache _cache;
        private readonly IDemoRequestContext _demoRequestContext;

        public AccessTokenValidationCache(IMemoryCache cache, IDemoRequestContext demoRequestContext)
        {
            _cache = cache;
            _demoRequestContext = demoRequestContext;
        }

        /// <summary>The cache scope of the current request: its demo session id, or "" for the normal store.</summary>
        public string CurrentScope => _demoRequestContext.IsDemo ? _demoRequestContext.SessionId ?? string.Empty : string.Empty;

        public bool TryGet(string userId, string scope, out AccessTokenAccountState? state)
        {
            return _cache.TryGetValue(EntryKey(scope, userId), out state) && state is not null;
        }

        /// <summary>
        /// Caches a state read from the database. A read that started at or before the latest
        /// eviction of the same key may predate the committed change, so it is not cached.
        /// </summary>
        public void Set(string userId, string scope, AccessTokenAccountState state, DateTimeOffset readStartedAt)
        {
            if (_cache.TryGetValue(WatermarkKey(scope, userId), out DateTimeOffset evictedAt) && readStartedAt <= evictedAt)
            {
                return;
            }

            _cache.Set(EntryKey(scope, userId), state, new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = EntryLifetime,
                Size = 1,
            });
        }

        public void Evict(string userId, string? demoSessionId = null)
        {
            if (string.IsNullOrWhiteSpace(userId))
            {
                return;
            }

            var scope = demoSessionId ?? CurrentScope;
            _cache.Remove(EntryKey(scope, userId));
            // Outlives any read that could have started before this eviction.
            _cache.Set(WatermarkKey(scope, userId), DateTimeOffset.UtcNow, new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = EntryLifetime + EntryLifetime,
                Size = 1,
            });
        }

        private static AccessTokenCacheKey EntryKey(string scope, string userId) => new(scope, userId, false);

        private static AccessTokenCacheKey WatermarkKey(string scope, string userId) => new(scope, userId, true);

        // A typed key cannot collide with other IMemoryCache users or with string concatenation of ids.
        private sealed record AccessTokenCacheKey(string Scope, string UserId, bool Watermark);
    }
}
