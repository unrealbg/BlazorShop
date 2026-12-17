namespace BlazorShop.Application.Services.Contracts.Authentication
{
    /// <summary>
    /// Per-instance cache of the account state that bearer validation checks on every request.
    /// Call <see cref="Evict"/> right after committing an account change that rotates the
    /// security stamp, lockout or confirmation, so this instance rejects old access JWTs at once.
    /// Other instances converge within the cache lifetime.
    /// </summary>
    public interface IAccessTokenValidationCache
    {
        /// <summary>
        /// Drops the cached state of <paramref name="userId"/>. When <paramref name="demoSessionId"/>
        /// is omitted, the current request's demo session (or the normal store) is used.
        /// </summary>
        void Evict(string userId, string? demoSessionId = null);
    }
}
