namespace BlazorShop.API.RateLimiting
{
    using System.Threading.RateLimiting;

    using BlazorShop.API.Options;

    using Microsoft.Extensions.Options;

    /// <summary>The user-keyed rate-limit policies.</summary>
    public static class UserRateLimitPolicies
    {
        public const string Checkout = nameof(Checkout);

        public const string Credential = nameof(Credential);

        public const string Upload = nameof(Upload);
    }

    /// <summary>
    /// One bucket. A typed key, not a concatenated string, so no policy, demo workspace, user
    /// id or address can be crafted to land in another's bucket.
    /// </summary>
    /// <param name="Policy">The <see cref="UserRateLimitPolicies"/> name.</param>
    /// <param name="DemoScope">The demo session id, or empty for the normal store.</param>
    /// <param name="IsAuthenticatedUser">Whether <paramref name="Subject"/> is a user id or a client address.</param>
    /// <param name="Subject">The user id, or the client address when no user is signed in.</param>
    public readonly record struct UserRateLimitPartitionKey(
        string Policy,
        string DemoScope,
        bool IsAuthenticatedUser,
        string Subject);

    /// <summary>
    /// Process-wide fixed-window limiter for authenticated mutations. Registered as a singleton,
    /// so the container disposes the partitions and their replenishment timers on shutdown.
    /// </summary>
    public sealed class UserRateLimiter : IAsyncDisposable, IDisposable
    {
        private readonly PartitionedRateLimiter<UserRateLimitPartitionKey> _limiter;

        public UserRateLimiter(IOptions<ApiRuntimeOptions> runtimeOptions)
        {
            var rateLimiting = runtimeOptions.Value.RateLimiting;
            IsEnabled = rateLimiting.Enabled;
            var policies = new Dictionary<string, UserRateLimitPolicyOptions>(StringComparer.Ordinal)
            {
                [UserRateLimitPolicies.Checkout] = rateLimiting.User.Checkout,
                [UserRateLimitPolicies.Credential] = rateLimiting.User.Credential,
                [UserRateLimitPolicies.Upload] = rateLimiting.User.Upload,
            };
            Policies = policies;

            // Same algorithm as the PublicApi and AuthApi policies: fixed window, no queue.
            _limiter = PartitionedRateLimiter.Create<UserRateLimitPartitionKey, UserRateLimitPartitionKey>(key =>
            {
                var policy = policies[key.Policy];
                return RateLimitPartition.GetFixedWindowLimiter(
                    key,
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = policy.PermitLimit,
                        Window = TimeSpan.FromSeconds(policy.WindowSeconds),
                        QueueLimit = 0,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        AutoReplenishment = true,
                    });
            });
        }

        /// <summary>Mirrors Runtime:RateLimiting:Enabled; when false no lease is ever taken.</summary>
        public bool IsEnabled { get; }

        public IReadOnlyDictionary<string, UserRateLimitPolicyOptions> Policies { get; }

        public ValueTask<RateLimitLease> AcquireAsync(UserRateLimitPartitionKey key, CancellationToken cancellationToken)
        {
            if (!Policies.ContainsKey(key.Policy))
            {
                throw new ArgumentOutOfRangeException(nameof(key), key.Policy, "Unknown user rate-limit policy.");
            }

            return _limiter.AcquireAsync(key, 1, cancellationToken);
        }

        public ValueTask DisposeAsync() => _limiter.DisposeAsync();

        public void Dispose() => _limiter.Dispose();
    }
}
