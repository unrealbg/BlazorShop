namespace BlazorShop.Infrastructure.Authentication
{
    using System.Security.Claims;

    using BlazorShop.Infrastructure.Data;

    using Microsoft.AspNetCore.Identity;
    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.Options;

    /// <summary>
    /// Checks a signature-valid access JWT against the account's current state. Returns null when
    /// the token may be used, otherwise the failure reason.
    /// </summary>
    public interface IAccessTokenValidator
    {
        Task<string?> ValidateAsync(ClaimsPrincipal principal, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// Request-scoped: a cache miss reads through the request's <see cref="AppDbContext"/>, so a
    /// demo request reads its isolated workspace and a normal request reads the normal store.
    /// </summary>
    public sealed class AccessTokenValidator : IAccessTokenValidator
    {
        private readonly AppDbContext _db;
        private readonly AccessTokenValidationCache _cache;
        private readonly IOptions<IdentityOptions> _identityOptions;

        public AccessTokenValidator(AppDbContext db, AccessTokenValidationCache cache, IOptions<IdentityOptions> identityOptions)
        {
            _db = db;
            _cache = cache;
            _identityOptions = identityOptions;
        }

        public async Task<string?> ValidateAsync(ClaimsPrincipal principal, CancellationToken cancellationToken = default)
        {
            var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
            var presentedStampHash = principal.FindFirstValue(SecurityStampHash.ClaimType);
            if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(presentedStampHash))
            {
                // Includes every token issued before stamp binding: the client refreshes it.
                return "The access token is not bound to an account security stamp.";
            }

            var scope = _cache.CurrentScope;
            if (!_cache.TryGet(userId, scope, out var state))
            {
                var readStartedAt = DateTimeOffset.UtcNow;
                var account = await _db.Users.AsNoTracking()
                    .Where(user => user.Id == userId)
                    .Select(user => new { user.SecurityStamp, user.LockoutEnabled, user.LockoutEnd, user.EmailConfirmed })
                    .SingleOrDefaultAsync(cancellationToken);
                if (account is null)
                {
                    return "The access token's account no longer exists.";
                }

                state = new AccessTokenAccountState(
                    SecurityStampHash.Compute(account.SecurityStamp),
                    account.LockoutEnabled,
                    account.LockoutEnd,
                    account.EmailConfirmed);
                _cache.Set(userId, scope, state, readStartedAt);
            }

            if (!SecurityStampHash.Matches(presentedStampHash, state!.SecurityStampHash))
            {
                return "The account security stamp changed after the access token was issued.";
            }

            if (state.IsLockedOut(DateTimeOffset.UtcNow))
            {
                return "The account is locked out.";
            }

            // Mirrors sign-in eligibility: confirmation is only enforced when it is required.
            var signIn = _identityOptions.Value.SignIn;
            if (!state.EmailConfirmed && (signIn.RequireConfirmedEmail || signIn.RequireConfirmedAccount))
            {
                return "The account email is not confirmed.";
            }

            return null;
        }
    }
}
