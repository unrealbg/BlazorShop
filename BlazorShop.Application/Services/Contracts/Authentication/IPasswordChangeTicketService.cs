namespace BlazorShop.Application.Services.Contracts.Authentication
{
    using BlazorShop.Domain.Entities.Identity;

    /// <summary>The verified content of a required-password-change ticket.</summary>
    public sealed record PasswordChangeTicket(string UserId, string SecurityStampHash, string DemoScope);

    /// <summary>
    /// Issues and reads the short-lived ticket that lets a user whose administrator requires a new
    /// password complete that change without receiving a session first.
    /// </summary>
    public interface IPasswordChangeTicketService
    {
        /// <summary>Binds the ticket to the user, the current security stamp and the demo scope.</summary>
        string Issue(AppUser user);

        /// <summary>
        /// Returns the ticket content, or null when it is malformed, tampered, expired or issued for
        /// another demo scope. The reason is deliberately not distinguished.
        /// </summary>
        PasswordChangeTicket? Read(string? ticket);

        /// <summary>Whether the ticket still belongs to the user's current security stamp.</summary>
        bool IsBoundTo(PasswordChangeTicket ticket, AppUser user);
    }
}
