namespace BlazorShop.API.RateLimiting
{
    using System.Security.Claims;

    using BlazorShop.Application.Services.Contracts.Demo;

    using Microsoft.AspNetCore.Mvc;
    using Microsoft.AspNetCore.Mvc.Filters;
    using Microsoft.Extensions.DependencyInjection;

    /// <summary>
    /// Limits an authenticated action per user and demo workspace. It runs as a resource filter:
    /// after authentication and authorization, so the user is known, but before model binding,
    /// so a rejected request never has its body read (an upload is not buffered, a checkout is
    /// not parsed). The global rate-limiter middleware and its position are unchanged.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = false)]
    public sealed class UserRateLimitAttribute : Attribute, IFilterFactory
    {
        public UserRateLimitAttribute(string policy)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(policy);
            Policy = policy;
        }

        public string Policy { get; }

        public bool IsReusable => true;

        public IFilterMetadata CreateInstance(IServiceProvider serviceProvider)
        {
            var limiter = serviceProvider.GetRequiredService<UserRateLimiter>();
            if (!limiter.Policies.ContainsKey(Policy))
            {
                throw new InvalidOperationException($"Unknown user rate-limit policy '{Policy}'.");
            }

            return new UserRateLimitFilter(Policy, limiter, serviceProvider.GetService<IDemoRequestContext>());
        }

        private sealed class UserRateLimitFilter(
            string policy,
            UserRateLimiter limiter,
            IDemoRequestContext? demoRequestContext) : IAsyncResourceFilter
        {
            public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
            {
                if (!limiter.IsEnabled)
                {
                    await next();
                    return;
                }

                var httpContext = context.HttpContext;
                bool acquired;
                TimeSpan? retryAfter;
                // A fixed window counts the permit when it is taken, so the lease is released at
                // once; holding it for the request would return nothing to the window.
                using (var lease = await limiter.AcquireAsync(ResolveKey(httpContext), httpContext.RequestAborted))
                {
                    acquired = lease.IsAcquired;
                    retryAfter = acquired ? null : RateLimitRejectionResponse.GetRetryAfter(lease);
                }

                if (acquired)
                {
                    await next();
                    return;
                }

                context.Result = new RejectedResult(retryAfter);
            }

            private UserRateLimitPartitionKey ResolveKey(HttpContext httpContext)
            {
                var demoScope = demoRequestContext is { IsDemo: true } ? demoRequestContext.SessionId ?? string.Empty : string.Empty;
                var userId = httpContext.User.Identity?.IsAuthenticated == true
                    ? httpContext.User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                    : null;
                return string.IsNullOrWhiteSpace(userId)
                    ? new UserRateLimitPartitionKey(
                        policy,
                        demoScope,
                        IsAuthenticatedUser: false,
                        httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown")
                    : new UserRateLimitPartitionKey(policy, demoScope, IsAuthenticatedUser: true, userId);
            }
        }

        private sealed class RejectedResult(TimeSpan? retryAfter) : IActionResult
        {
            public Task ExecuteResultAsync(ActionContext context) =>
                RateLimitRejectionResponse.WriteAsync(context.HttpContext, retryAfter, context.HttpContext.RequestAborted);
        }
    }
}
