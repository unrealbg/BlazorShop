namespace BlazorShop.Domain.Contracts.Authentication
{
    using System.Security.Claims;

    using BlazorShop.Domain.Entities.Identity;

    public interface IAppTokenManager
    {
        string GetReFreshToken();

        RefreshToken CreateRefreshToken(string userId, string refreshToken, string? createdByIp = null, string? userAgent = null);

        List<Claim> GetUserClaimsFromToken(string token);

        Task<RefreshToken?> GetRefreshTokenAsync(string refreshToken);

        Task<bool> ValidateRefreshTokenAsync(string refreshToken);

        bool IsRefreshTokenActive(RefreshToken refreshToken);

        Task<int> AddRefreshTokenAsync(RefreshToken refreshToken);

        Task<RefreshRotationResult?> RotateRefreshTokenAsync(string refreshToken, string? ipAddress = null,
            string? userAgent = null, CancellationToken cancellationToken = default);

        Task<bool> RevokeRefreshSessionAsync(string refreshToken, string? ipAddress = null,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Runs <paramref name="changePassword"/> and the resulting session revocation in one
        /// transaction under the account lock. A valid refresh credential of the same account is
        /// rotated (keeping its family start) while every other active token is revoked; without
        /// one, every active token is revoked and nothing is issued.
        /// </summary>
        Task<PasswordChangeSessionResult> ChangePasswordAndRotateSessionAsync(string userId, string? presentedRefreshToken,
            Func<Task<bool>> changePassword, string? ipAddress = null, string? userAgent = null,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Runs <paramref name="changeAccount"/> (an Identity credential change that rotates the
        /// security stamp) in one transaction under the account lock and revokes every active
        /// refresh token of the account with it. Nothing is issued: the user signs in again.
        /// Returns SessionsRevoked when committed, PasswordRejected when the change was refused.
        /// </summary>
        Task<PasswordChangeSessionResult> ChangeAccountAndRevokeAllSessionsAsync(string userId,
            Func<Task<bool>> changeAccount, string? ipAddress = null, CancellationToken cancellationToken = default);

        Task<int> RevokeRefreshTokenAsync(string refreshToken, string? revokedByIp = null, string? replacedByRefreshToken = null);

        Task<int> RevokeRefreshTokenFamilyAsync(string refreshToken, string? revokedByIp = null);

        Task<int> RevokeUserRefreshTokensAsync(string userId);

        string GenerateAccessToken(List<Claim> claims);
    }
}
