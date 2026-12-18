namespace BlazorShop.Infrastructure.Repositories.Authentication
{
    using System.IdentityModel.Tokens.Jwt;
    using System.Net;
    using System.Security.Claims;
    using System.Security.Cryptography;
    using System.Text;

    using BlazorShop.Domain.Contracts.Authentication;
    using BlazorShop.Domain.Entities.Identity;
    using BlazorShop.Infrastructure.Authentication;
    using BlazorShop.Infrastructure.Data;

    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.Configuration;
    using Microsoft.IdentityModel.Tokens;

    public class AppTokenManager : IAppTokenManager
    {
        private const int RefreshTokenLifetimeDaysDefault = 14;
        private const int RefreshTokenFamilyLifetimeDaysDefault = 30;
        private const int AccessTokenLifetimeMinutesDefault = 15;

        private readonly AppDbContext _context;
        private readonly IConfiguration _config;
        private readonly IAppUserManager _userManager;

        public AppTokenManager(AppDbContext context, IConfiguration config, IAppUserManager userManager)
        {
            _context = context;
            _config = config;
            _userManager = userManager;
        }

        public string GetReFreshToken()
        {
            const int byteSize = 64;
            byte[] randomBytes = new byte[byteSize];

            using var rng = RandomNumberGenerator.Create();
            rng.GetBytes(randomBytes);

            string token = Convert.ToBase64String(randomBytes);

            return WebUtility.UrlEncode(token);
        }

        public RefreshToken CreateRefreshToken(string userId, string refreshToken, string? createdByIp = null, string? userAgent = null)
        {
            var createdAtUtc = DateTime.UtcNow;

            // A login starts a new family. The account stamp is bound when the token is
            // persisted under the account lock (AddRefreshTokenAsync).
            return new RefreshToken
            {
                UserId = userId,
                TokenHash = HashRefreshToken(refreshToken),
                CreatedAtUtc = createdAtUtc,
                FamilyCreatedAtUtc = createdAtUtc,
                ExpiresAtUtc = CapExpiry(createdAtUtc, createdAtUtc),
                CreatedByIp = createdByIp,
                UserAgent = userAgent,
            };
        }

        public List<Claim> GetUserClaimsFromToken(string token)
        {
            var tokenHandler = new JwtSecurityTokenHandler();
            var jwtToken = tokenHandler.ReadJwtToken(token);

            return jwtToken is not null ? jwtToken.Claims.ToList() : [];
        }

        public async Task<RefreshToken?> GetRefreshTokenAsync(string refreshToken)
        {
            if (string.IsNullOrWhiteSpace(refreshToken))
            {
                return null;
            }

            var refreshTokenHash = HashRefreshToken(refreshToken);
            return await _context.RefreshTokens.FirstOrDefaultAsync(_ => _.TokenHash == refreshTokenHash);
        }

        public async Task<bool> ValidateRefreshTokenAsync(string refreshToken)
        {
            var storedRefreshToken = await GetRefreshTokenAsync(refreshToken);
            return storedRefreshToken is not null && IsRefreshTokenActive(storedRefreshToken);
        }

        public bool IsRefreshTokenActive(RefreshToken refreshToken)
        {
            return refreshToken.RevokedAtUtc is null && refreshToken.ExpiresAtUtc > DateTime.UtcNow;
        }

        public async Task<int> AddRefreshTokenAsync(RefreshToken refreshToken)
        {
            if (!_context.Database.IsNpgsql())
            {
                var user = await _context.Users.AsNoTracking().SingleOrDefaultAsync(user => user.Id == refreshToken.UserId);
                if (user is null || !await _userManager.CanRefreshSignInAsync(user))
                {
                    return 0;
                }

                refreshToken.SecurityStampHash ??= SecurityStampHash.Compute(user.SecurityStamp);
                return await SaveRefreshTokenAsync(refreshToken);
            }

            return await _context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var transaction = await _context.Database.BeginTransactionAsync();
                // Serialize issuance with Identity's account update. A request that read the
                // user before an admin lock must not insert a replacement after that lock.
                var user = await _context.Users.FromSqlInterpolated(
                    $"SELECT * FROM \"AspNetUsers\" WHERE \"Id\" = {refreshToken.UserId} FOR UPDATE")
                    .AsNoTracking().SingleOrDefaultAsync();
                if (user is null || !await _userManager.CanRefreshSignInAsync(user))
                {
                    return 0;
                }

                // Bind the stamp read under the account lock, so a concurrent password change
                // or admin action cannot leave a token bound to a superseded stamp.
                refreshToken.SecurityStampHash ??= SecurityStampHash.Compute(user.SecurityStamp);

                // The client-generated ID makes a retry after an uncertain commit safe.
                var existing = await _context.RefreshTokens.AsNoTracking()
                    .SingleOrDefaultAsync(token => token.Id == refreshToken.Id);
                if (existing is not null)
                {
                    return IsRefreshTokenActive(existing) ? 1 : 0;
                }

                try
                {
                    var saved = await SaveRefreshTokenAsync(refreshToken);
                    await transaction.CommitAsync();
                    return saved;
                }
                catch
                {
                    _context.Entry(refreshToken).State = EntityState.Detached;
                    throw;
                }
            });
        }

        private async Task<int> SaveRefreshTokenAsync(RefreshToken refreshToken)
        {
            _context.RefreshTokens.Add(refreshToken);

            return await _context.SaveChangesAsync();
        }

        public async Task<int> RevokeUserRefreshTokensAsync(string userId)
        {
            if (!_context.Database.IsNpgsql()) return await RevokeUserTokensCoreAsync(userId);
            return await _context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var transaction = await _context.Database.BeginTransactionAsync();
                await _context.Users.FromSqlInterpolated(
                    $"SELECT * FROM \"AspNetUsers\" WHERE \"Id\" = {userId} FOR UPDATE").AsNoTracking().SingleOrDefaultAsync();
                var count = await RevokeUserTokensCoreAsync(userId);
                await transaction.CommitAsync();
                return count;
            });
        }

        private async Task<int> RevokeUserTokensCoreAsync(string userId)
        {
            var now = DateTime.UtcNow;
            var activeTokens = _context.RefreshTokens.Where(token => token.UserId == userId && token.RevokedAtUtc == null);
            if (_context.Database.IsRelational())
            {
                return await activeTokens.ExecuteUpdateAsync(update => update.SetProperty(token => token.RevokedAtUtc, now));
            }

            foreach (var token in await activeTokens.ToListAsync()) token.RevokedAtUtc = now;
            return await _context.SaveChangesAsync();
        }

        public async Task<int> RevokeRefreshTokenAsync(string refreshToken, string? revokedByIp = null, string? replacedByRefreshToken = null)
        {
            var storedRefreshToken = await GetRefreshTokenAsync(refreshToken);

            if (storedRefreshToken is null)
            {
                return 0;
            }

            var hasChanges = false;

            if (storedRefreshToken.RevokedAtUtc is null)
            {
                storedRefreshToken.RevokedAtUtc = DateTime.UtcNow;
                storedRefreshToken.RevokedByIp = revokedByIp;
                hasChanges = true;
            }

            if (!string.IsNullOrWhiteSpace(replacedByRefreshToken)
                && string.IsNullOrWhiteSpace(storedRefreshToken.ReplacedByTokenHash))
            {
                storedRefreshToken.ReplacedByTokenHash = HashRefreshToken(replacedByRefreshToken);
                hasChanges = true;
            }

            return hasChanges ? await _context.SaveChangesAsync() : 0;
        }

        public async Task<int> RevokeRefreshTokenFamilyAsync(string refreshToken, string? revokedByIp = null)
        {
            var storedRefreshToken = await GetRefreshTokenAsync(refreshToken);

            if (storedRefreshToken is null || string.IsNullOrWhiteSpace(storedRefreshToken.ReplacedByTokenHash))
            {
                return 0;
            }

            var revokedCount = 0;
            var nextTokenHash = storedRefreshToken.ReplacedByTokenHash;

            while (!string.IsNullOrWhiteSpace(nextTokenHash))
            {
                var descendantRefreshToken = await _context.RefreshTokens.FirstOrDefaultAsync(_ => _.TokenHash == nextTokenHash);

                if (descendantRefreshToken is null)
                {
                    break;
                }

                if (descendantRefreshToken.RevokedAtUtc is null)
                {
                    descendantRefreshToken.RevokedAtUtc = DateTime.UtcNow;
                    descendantRefreshToken.RevokedByIp = revokedByIp;
                    revokedCount++;
                }

                nextTokenHash = descendantRefreshToken.ReplacedByTokenHash;
            }

            return revokedCount > 0 ? await _context.SaveChangesAsync() : 0;
        }

        public Task<RefreshRotationResult?> RotateRefreshTokenAsync(string refreshToken, string? ipAddress = null,
            string? userAgent = null, CancellationToken cancellationToken = default)
        {
            return WithRefreshSessionLockAsync<RefreshRotationResult?>(refreshToken, null, async token =>
            {
                var user = await _context.Users.AsNoTracking().SingleOrDefaultAsync(user => user.Id == token.UserId, cancellationToken);
                if (!IsRefreshTokenActive(token) || user is null || string.IsNullOrWhiteSpace(user.Email)
                    || !await _userManager.CanRefreshSignInAsync(user))
                {
                    await RevokeLockedChainAsync(token, ipAddress, cancellationToken);
                    return null;
                }

                var now = DateTime.UtcNow;
                var currentStampHash = SecurityStampHash.Compute(user.SecurityStamp);
                if (IsFamilyExpired(token, now)
                    || (token.SecurityStampHash is not null
                        && !string.Equals(token.SecurityStampHash, currentStampHash, StringComparison.Ordinal)))
                {
                    // An exhausted family or a superseded account stamp ends only this active
                    // leaf. Neither is replay evidence, so no other token or family is touched.
                    await RevokeActiveLeafAsync(token, ipAddress, now, cancellationToken);
                    return null;
                }

                var claims = await _userManager.GetUserClaimsAsync(user.Email);
                cancellationToken.ThrowIfCancellationRequested();
                // A legacy token (no stamp hash) is bound here, on its first rotation.
                var rawReplacement = await RotateLockedTokenAsync(token, currentStampHash, ipAddress, userAgent, cancellationToken);
                return new RefreshRotationResult(rawReplacement, claims);
            }, cancellationToken);
        }

        public async Task<PasswordChangeSessionResult> ChangePasswordAndRotateSessionAsync(string userId, string? presentedRefreshToken,
            Func<Task<bool>> changePassword, string? ipAddress = null, string? userAgent = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(changePassword);
            // Same contract as the refresh lock: no unsafe non-transactional provider fallback.
            if (string.IsNullOrWhiteSpace(userId) || !_context.Database.IsNpgsql())
            {
                return PasswordChangeSessionResult.Failed;
            }

            var presentedHash = string.IsNullOrWhiteSpace(presentedRefreshToken) ? null : HashRefreshToken(presentedRefreshToken);
            var attempted = false;
            try
            {
                return await _context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    // Never replay a password change or credential issuance after an ambiguous outcome.
                    if (attempted) return PasswordChangeSessionResult.Failed;
                    attempted = true;
                    await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
                    // Lock the account FIRST, matching refresh rotation and Identity's admin UPDATE.
                    var locked = await _context.Users.FromSqlInterpolated(
                        $"SELECT * FROM \"AspNetUsers\" WHERE \"Id\" = {userId} FOR UPDATE")
                        .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
                    if (locked is null) return PasswordChangeSessionResult.Failed;
                    var previousStampHash = SecurityStampHash.Compute(locked.SecurityStamp);

                    // Identity writes the new hash and rotated security stamp through this same
                    // DbContext, so they commit atomically with the session revocation below.
                    if (!await changePassword()) return PasswordChangeSessionResult.PasswordRejected;

                    var user = await _context.Users.AsNoTracking().SingleAsync(item => item.Id == userId, cancellationToken);
                    var now = DateTime.UtcNow;
                    var presented = presentedHash is null
                        ? null
                        : await _context.RefreshTokens.FromSqlInterpolated(
                            $"SELECT * FROM \"RefreshTokens\" WHERE \"TokenHash\" = {presentedHash} FOR UPDATE")
                            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
                    var continueSession = presented is not null
                        && string.Equals(presented.UserId, userId, StringComparison.Ordinal)
                        && IsRefreshTokenActive(presented)
                        && !IsFamilyExpired(presented, now)
                        // A token already bound to a superseded stamp must not be revived here.
                        && (presented.SecurityStampHash is null
                            || string.Equals(presented.SecurityStampHash, previousStampHash, StringComparison.Ordinal))
                        && !string.IsNullOrWhiteSpace(user.Email)
                        && await _userManager.CanRefreshSignInAsync(user);
                    Guid? keptTokenId = continueSession ? presented!.Id : null;

                    // Every other active token ends, including legacy tokens with no stamp hash.
                    await _context.RefreshTokens
                        .Where(token => token.UserId == userId && token.RevokedAtUtc == null
                            && (keptTokenId == null || token.Id != keptTokenId))
                        .ExecuteUpdateAsync(update => update
                            .SetProperty(token => token.RevokedAtUtc, now)
                            .SetProperty(token => token.RevokedByIp, ipAddress), cancellationToken);

                    if (!continueSession)
                    {
                        await transaction.CommitAsync(cancellationToken);
                        cancellationToken.ThrowIfCancellationRequested();
                        return PasswordChangeSessionResult.Revoked(presentedCredentialRejected: presentedHash is not null);
                    }

                    var claims = await _userManager.GetUserClaimsAsync(user.Email!);
                    cancellationToken.ThrowIfCancellationRequested();
                    var rawReplacement = await RotateLockedTokenAsync(presented!, SecurityStampHash.Compute(user.SecurityStamp),
                        ipAddress, userAgent, cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                    // No credential escapes unless commit completed and the caller still waits.
                    cancellationToken.ThrowIfCancellationRequested();
                    return PasswordChangeSessionResult.Rotated(rawReplacement, claims);
                });
            }
            catch (Exception exception) when (exception is System.Data.Common.DbException
                or DbUpdateException or TimeoutException or OperationCanceledException)
            {
                // The commit outcome may be unknown; return no credential and never retry.
                return PasswordChangeSessionResult.Failed;
            }
        }

        // Same account-first lock and single transaction as a password change, with no presented
        // credential: every active refresh token ends and nothing is issued.
        public Task<PasswordChangeSessionResult> ChangeAccountAndRevokeAllSessionsAsync(string userId,
            Func<Task<bool>> changeAccount, string? ipAddress = null, CancellationToken cancellationToken = default) =>
            ChangePasswordAndRotateSessionAsync(userId, presentedRefreshToken: null, changeAccount, ipAddress,
                userAgent: null, cancellationToken);

        // Issues the successor of a locked, active token inside the caller's transaction:
        // same family start, the given stamp hash, and an expiry capped by the family bound.
        private async Task<string> RotateLockedTokenAsync(RefreshToken token, string stampHash, string? ipAddress,
            string? userAgent, CancellationToken cancellationToken)
        {
            var rawReplacement = GetReFreshToken();
            var now = DateTime.UtcNow;
            var replacement = CreateRefreshToken(token.UserId, rawReplacement, ipAddress, userAgent);
            replacement.FamilyCreatedAtUtc = token.FamilyCreatedAtUtc;
            replacement.ExpiresAtUtc = CapExpiry(token.FamilyCreatedAtUtc, now);
            replacement.SecurityStampHash = stampHash;
            _context.RefreshTokens.Add(replacement);
            await _context.SaveChangesAsync(cancellationToken);
            await _context.RefreshTokens.Where(current => current.Id == token.Id).ExecuteUpdateAsync(update => update
                .SetProperty(current => current.RevokedAtUtc, now)
                .SetProperty(current => current.RevokedByIp, ipAddress)
                .SetProperty(current => current.ReplacedByTokenHash, replacement.TokenHash), cancellationToken);
            return rawReplacement;
        }

        private async Task RevokeActiveLeafAsync(RefreshToken token, string? ipAddress, DateTime revokedAtUtc,
            CancellationToken cancellationToken)
        {
            await _context.RefreshTokens.Where(current => current.Id == token.Id && current.RevokedAtUtc == null)
                .ExecuteUpdateAsync(update => update
                    .SetProperty(current => current.RevokedAtUtc, revokedAtUtc)
                    .SetProperty(current => current.RevokedByIp, ipAddress), cancellationToken);
        }

        public Task<bool> RevokeRefreshSessionAsync(string refreshToken, string? ipAddress = null,
            CancellationToken cancellationToken = default)
        {
            return WithRefreshSessionLockAsync(refreshToken, true, async token =>
            {
                // Logout of a credential racing rotation also revokes its successor, but
                // never touches another independently established browser session.
                await RevokeLockedChainAsync(token, ipAddress, cancellationToken);
                return true;
            }, cancellationToken, failure: false);
        }

        private async Task<T> WithRefreshSessionLockAsync<T>(string refreshToken, T missing,
            Func<RefreshToken, Task<T>> action, CancellationToken cancellationToken, T failure = default!)
        {
            // The production and demo stores are PostgreSQL. No unsafe non-transactional
            // fallback for providers that cannot uphold this contract.
            if (!_context.Database.IsNpgsql()) return failure;
            if (string.IsNullOrWhiteSpace(refreshToken)) return missing;
            var hash = HashRefreshToken(refreshToken);
            var attempted = false;
            try
            {
                return await _context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    // EF's configured strategy permits an explicit transaction here. It
                    // must NEVER replay this credential operation, even after an ambiguous
                    // commit/disposal failure. A second invocation performs no database IO.
                    if (attempted) return failure;
                    attempted = true;
                    var userId = await _context.RefreshTokens.AsNoTracking().Where(token => token.TokenHash == hash)
                        .Select(token => token.UserId).SingleOrDefaultAsync(cancellationToken);
                    if (userId is null) return missing;
                    await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
                    // All session operations lock account FIRST, matching Identity's admin
                    // UPDATE. READ COMMITTED then sees the latest committed token state.
                    var user = await _context.Users.FromSqlInterpolated(
                        $"SELECT * FROM \"AspNetUsers\" WHERE \"Id\" = {userId} FOR UPDATE")
                        .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
                    if (user is null) return missing;
                    var token = await _context.RefreshTokens.FromSqlInterpolated(
                        $"SELECT * FROM \"RefreshTokens\" WHERE \"TokenHash\" = {hash} FOR UPDATE")
                        .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
                    if (token is null) return missing;
                    var result = await action(token);
                    await transaction.CommitAsync(cancellationToken);
                    // No credential escapes unless commit completed and the caller still
                    // accepts the response. A lost response requires a fresh login.
                    cancellationToken.ThrowIfCancellationRequested();
                    return result;
                });
            }
            catch (Exception exception) when (exception is System.Data.Common.DbException
                or DbUpdateException or TimeoutException or OperationCanceledException)
            {
                // Do not return credentials or retry after an unknown commit outcome.
                return failure;
            }
        }

        private async Task RevokeLockedChainAsync(RefreshToken root, string? ipAddress, CancellationToken cancellationToken)
        {
            var token = root;
            var visited = new HashSet<string>(StringComparer.Ordinal);
            // Capture after acquiring the account lock. PostgreSQL now() is fixed
            // at transaction start, potentially before a waited-for successor existed.
            var revokedAtUtc = DateTime.UtcNow;
            while (visited.Add(token.TokenHash))
            {
                await _context.RefreshTokens.Where(current => current.Id == token.Id && current.RevokedAtUtc == null)
                    .ExecuteUpdateAsync(update => update.SetProperty(current => current.RevokedAtUtc, revokedAtUtc)
                        .SetProperty(current => current.RevokedByIp, ipAddress), cancellationToken);
                if (string.IsNullOrWhiteSpace(token.ReplacedByTokenHash)) break;
                token = await _context.RefreshTokens.AsNoTracking().SingleOrDefaultAsync(current =>
                    current.UserId == root.UserId && current.TokenHash == token.ReplacedByTokenHash, cancellationToken);
                if (token is null) break;
            }
        }

        public string GenerateAccessToken(List<Claim> claims)
        {
            var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_config["JWT:Key"]!));
            var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
            var expiration = DateTime.UtcNow.AddMinutes(GetAccessTokenLifetimeMinutes());
            var token = new JwtSecurityToken(
                _config["JWT:Issuer"],
                _config["JWT:Audience"],
                claims,
                expires: expiration,
                signingCredentials: credentials);

            return new JwtSecurityTokenHandler().WriteToken(token);
        }

        private int GetRefreshTokenLifetimeDays()
        {
            return int.TryParse(_config["Runtime:Security:RefreshTokenLifetimeDays"], out var configuredDays)
                && configuredDays > 0
                    ? configuredDays
                    : RefreshTokenLifetimeDaysDefault;
        }

        private int GetRefreshTokenFamilyLifetimeDays()
        {
            return int.TryParse(_config["Runtime:Security:RefreshTokenFamilyLifetimeDays"], out var configuredDays)
                && configuredDays > 0
                    ? configuredDays
                    : RefreshTokenFamilyLifetimeDaysDefault;
        }

        // Sliding expiry from now, never past the family's absolute bound.
        private DateTime CapExpiry(DateTime familyCreatedAtUtc, DateTime nowUtc)
        {
            var sliding = nowUtc.AddDays(GetRefreshTokenLifetimeDays());
            var absolute = familyCreatedAtUtc.AddDays(GetRefreshTokenFamilyLifetimeDays());
            return sliding < absolute ? sliding : absolute;
        }

        private bool IsFamilyExpired(RefreshToken token, DateTime nowUtc) =>
            token.FamilyCreatedAtUtc.AddDays(GetRefreshTokenFamilyLifetimeDays()) <= nowUtc;

        private int GetAccessTokenLifetimeMinutes()
        {
            return int.TryParse(_config["Runtime:Security:AccessTokenLifetimeMinutes"], out var configuredMinutes)
                && configuredMinutes > 0
                    ? configuredMinutes
                    : AccessTokenLifetimeMinutesDefault;
        }

        private static string HashRefreshToken(string refreshToken)
        {
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(refreshToken)));
        }
    }
}
