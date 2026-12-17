namespace BlazorShop.Infrastructure.Authentication
{
    using System.Security.Cryptography;
    using System.Text;

    /// <summary>
    /// The account security stamp is the single invalidation version for access JWTs and refresh
    /// tokens. Only its SHA-256 hex is stored on refresh tokens and carried in access JWTs.
    /// </summary>
    public static class SecurityStampHash
    {
        /// <summary>Access-JWT claim carrying the stamp hash the token was issued for.</summary>
        public const string ClaimType = "sstamp";

        public static string Compute(string? securityStamp)
        {
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(securityStamp ?? string.Empty)));
        }

        public static bool Matches(string? presentedHash, string currentHash)
        {
            return presentedHash is not null
                && CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(presentedHash),
                    Encoding.ASCII.GetBytes(currentHash));
        }
    }
}
