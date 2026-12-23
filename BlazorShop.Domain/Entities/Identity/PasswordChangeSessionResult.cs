namespace BlazorShop.Domain.Entities.Identity;

using System.Security.Claims;

public enum PasswordChangeSessionOutcome
{
    /// <summary>Identity rejected the password change; nothing was committed.</summary>
    PasswordRejected,

    /// <summary>The password changed, every other session was revoked and the caller's family was rotated.</summary>
    SessionRotated,

    /// <summary>The password changed and every session was revoked; no replacement credential was issued.</summary>
    SessionsRevoked,

    /// <summary>The outcome is unknown (database failure or uncertain commit); no credential is returned.</summary>
    Failed,
}

// Internal, ephemeral result. Never serialize or log the replacement credential.
public sealed class PasswordChangeSessionResult
{
    private PasswordChangeSessionResult(
        PasswordChangeSessionOutcome outcome,
        string? refreshToken,
        List<Claim>? claims,
        bool presentedCredentialRejected)
    {
        Outcome = outcome;
        RefreshToken = refreshToken;
        Claims = claims;
        PresentedCredentialRejected = presentedCredentialRejected;
    }

    public PasswordChangeSessionOutcome Outcome { get; }

    public string? RefreshToken { get; }

    public List<Claim>? Claims { get; }

    /// <summary>A refresh credential was presented but could not continue the session.</summary>
    public bool PresentedCredentialRejected { get; }

    public static PasswordChangeSessionResult PasswordRejected { get; } =
        new(PasswordChangeSessionOutcome.PasswordRejected, null, null, false);

    public static PasswordChangeSessionResult Failed { get; } =
        new(PasswordChangeSessionOutcome.Failed, null, null, false);

    public static PasswordChangeSessionResult Rotated(string refreshToken, List<Claim> claims) =>
        new(PasswordChangeSessionOutcome.SessionRotated, refreshToken, claims, false);

    public static PasswordChangeSessionResult Revoked(bool presentedCredentialRejected) =>
        new(PasswordChangeSessionOutcome.SessionsRevoked, null, null, presentedCredentialRejected);
}
