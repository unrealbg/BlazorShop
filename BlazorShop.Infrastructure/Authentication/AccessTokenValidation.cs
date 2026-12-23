namespace BlazorShop.Infrastructure.Authentication
{
    using Microsoft.AspNetCore.Authentication.JwtBearer;
    using Microsoft.Extensions.DependencyInjection;

    internal static class AccessTokenValidation
    {
        // Runs after signature, issuer, audience, lifetime and demo-binding validation. A token the
        // validator rejects gets 401. A missing validator or a failed account lookup throws: the
        // request is never authenticated, and the exception middleware answers 500, so a transient
        // database error does not look like a revoked session and does not sign clients out.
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
