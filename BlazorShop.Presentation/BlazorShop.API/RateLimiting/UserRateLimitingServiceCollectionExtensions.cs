namespace BlazorShop.API.RateLimiting
{
    using BlazorShop.API.Options;

    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.DependencyInjection.Extensions;
    using Microsoft.Extensions.Options;

    public static class UserRateLimitingServiceCollectionExtensions
    {
        /// <summary>
        /// Registers the user-keyed limiter and validates its policies at startup, whether or not
        /// rate limiting is enabled. Expects <see cref="ApiRuntimeOptions"/> to be bound.
        /// </summary>
        public static IServiceCollection AddUserRateLimiting(this IServiceCollection services)
        {
            services.TryAddEnumerable(
                ServiceDescriptor.Singleton<IValidateOptions<ApiRuntimeOptions>, UserRateLimitingOptionsValidator>());
            services.AddOptions<ApiRuntimeOptions>().ValidateOnStart();
            services.TryAddSingleton<UserRateLimiter>();
            return services;
        }
    }

    public sealed class UserRateLimitingOptionsValidator : IValidateOptions<ApiRuntimeOptions>
    {
        public ValidateOptionsResult Validate(string? name, ApiRuntimeOptions options)
        {
            var user = options.RateLimiting.User;
            var failures = new List<string>();
            AddFailure(failures, nameof(UserRateLimitingOptions.Checkout), user.Checkout);
            AddFailure(failures, nameof(UserRateLimitingOptions.Credential), user.Credential);
            AddFailure(failures, nameof(UserRateLimitingOptions.Upload), user.Upload);
            return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
        }

        private static void AddFailure(List<string> failures, string policy, UserRateLimitPolicyOptions? options)
        {
            if (options is null || !options.IsValid())
            {
                failures.Add(
                    $"{ApiRuntimeOptions.SectionName}:RateLimiting:User:{policy} PermitLimit and WindowSeconds must be positive.");
            }
        }
    }
}
