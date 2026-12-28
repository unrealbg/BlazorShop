namespace BlazorShop.Domain.Contracts.Authentication
{
    using System.Security.Claims;

    using BlazorShop.Domain.Entities.Identity;

    public interface IAppUserManager
    {
        Task<bool> CreateUserAsync(AppUser user);

        Task<UserLoginResult> LoginUserAsync(AppUser user);

        Task<bool> CanRefreshSignInAsync(AppUser user);

        Task<AppUser?> GetUserByEmailAsync(string email);

        Task<AppUser?> GetUserByIdAsync(string id);

        Task<IEnumerable<AppUser?>> GetAllUsersAsync();

        Task<int> RemoveUserByEmail(string email);

        Task<List<Claim>> GetUserClaimsAsync(string email);

        Task<bool> ChangePasswordAsync(AppUser user, string currentPassword, string newPassword);

        Task<bool> CheckPasswordAsync(AppUser user, string password);

        Task<string> GenerateEmailConfirmationTokenAsync(AppUser user);

        Task<bool> ConfirmEmailAsync(AppUser user, string token);

        /// <summary>
        /// Updates the profile fields only; the sign-in email and user name never change here.
        /// A null <paramref name="defaultShippingAddress"/> keeps the saved address.
        /// </summary>
        Task<bool> UpdateUserAsync(string userId, string fullName, string? phoneNumber, DefaultShippingAddress? defaultShippingAddress);

        /// <summary>Whether another account already uses <paramref name="email"/> as its email or user name.</summary>
        Task<bool> IsEmailInUseAsync(string email, string exceptUserId);

        Task<string> GenerateChangeEmailTokenAsync(AppUser user, string newEmail);

        /// <summary>
        /// Verifies the change-email token, then sets the confirmed email and the matching user
        /// name (each rotates the security stamp). Run it inside the caller's transaction: a
        /// failure of the second step must roll back the first.
        /// </summary>
        Task<bool> ChangeEmailAndUserNameAsync(AppUser user, string newEmail, string token);

    }
}
