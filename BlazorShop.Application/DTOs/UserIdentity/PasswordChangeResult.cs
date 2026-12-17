namespace BlazorShop.Application.DTOs.UserIdentity
{
    /// <summary>
    /// Internal outcome of a password change. <see cref="RefreshToken"/> is the rotated refresh
    /// credential for the caller's cookie and must never be serialized into a response body.
    /// </summary>
    public sealed record PasswordChangeResult(
        bool Success,
        string Message,
        string? Token = null,
        string? RefreshToken = null,
        bool ClearRefreshCookie = false);

    /// <summary>
    /// Additive response payload: the fresh access token for the caller's continued session.
    /// </summary>
    public sealed record PasswordChangeSession(string Token);
}
