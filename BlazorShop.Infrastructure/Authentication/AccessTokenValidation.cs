namespace BlazorShop.Infrastructure.Authentication
{
    using Microsoft.AspNetCore.Authentication.JwtBearer;
    using Microsoft.Extensions.DependencyInjection;

    internal static class AccessTokenValidation
    {
        // Runs after signature, issuer, audience, lifetime and demo-binding validation. A missing
        // validator or a failed account lookup fails authentication closed (HTTP 401).
        public static async Task ValidateAsync(TokenValidatedContext context)
        {
            var validator = context.HttpContext.RequestServices.GetRequiredService<IAccessTokenValidator>();
            var failure = await validator.ValidateAsync(context.Principal!, context.HttpContext.RequestAborted);
            if (failure is not null)
            {
                context.Fail(failure);
            }
        }
    }
}
