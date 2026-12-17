namespace BlazorShop.Domain.Entities.Identity
{
    public class RefreshToken
    {
        public Guid Id { get; set; } = Guid.NewGuid();

        public string UserId { get; set; } = string.Empty;

        public string TokenHash { get; set; } = string.Empty;

        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

        public DateTime ExpiresAtUtc { get; set; }

        /// <summary>
        /// Creation time of the family's first token. Copied unchanged on every rotation and
        /// used to enforce the absolute family lifetime independently of sliding expiry.
        /// </summary>
        public DateTime FamilyCreatedAtUtc { get; set; }

        /// <summary>
        /// SHA-256 hex of the account security stamp the token was bound to. Null only for
        /// tokens issued before stamp binding existed; those are bound on first rotation.
        /// </summary>
        public string? SecurityStampHash { get; set; }

        public DateTime? RevokedAtUtc { get; set; }

        public string? ReplacedByTokenHash { get; set; }

        public string? CreatedByIp { get; set; }

        public string? RevokedByIp { get; set; }

        public string? UserAgent { get; set; }
    }
}
