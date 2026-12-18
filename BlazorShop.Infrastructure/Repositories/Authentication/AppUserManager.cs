namespace BlazorShop.Infrastructure.Repositories.Authentication
{
    using System.Security.Claims;

    using BlazorShop.Domain.Contracts.Authentication;
    using BlazorShop.Domain.Entities.Identity;
    using BlazorShop.Application.Services.Contracts.Demo;
    using BlazorShop.Infrastructure.Authentication;
    using BlazorShop.Infrastructure.Data;

    using Microsoft.AspNetCore.Identity;
    using Microsoft.EntityFrameworkCore;

    public class AppUserManager : IAppUserManager
    {
        private readonly UserManager<AppUser> _userManager;
        private readonly SignInManager<AppUser> _signInManager;
        private readonly IAppRoleManager _roleManager;
        private readonly AppDbContext _context;
        private readonly IDemoRequestContext _demoRequestContext;

        public AppUserManager(
            IAppRoleManager roleManager,
            UserManager<AppUser> userManager,
            SignInManager<AppUser> signInManager,
            AppDbContext context,
            IDemoRequestContext demoRequestContext)
        {
            _roleManager = roleManager;
            _userManager = userManager;
            _signInManager = signInManager;
            _context = context;
            _demoRequestContext = demoRequestContext;
        }

        public async Task<bool> CreateUserAsync(AppUser user)
        {
            var currentUser = await GetUserByEmailAsync(user.Email!);

            if (currentUser != null)
            {
                return false;
            }

            var result = await _userManager.CreateAsync(user!, user!.PasswordHash!);

            return result.Succeeded;
        }

        public async Task<UserLoginResult> LoginUserAsync(AppUser user)
        {
            var currentUser = await GetUserByEmailAsync(user.Email!);

            if (currentUser == null)
            {
                return new UserLoginResult(false);
            }

            string? roleName = await _roleManager.GetUserRoleAsync(user.Email!);

            if (string.IsNullOrEmpty(roleName))
            {
                return new UserLoginResult(false);
            }

            var result = await _signInManager.CheckPasswordSignInAsync(currentUser, user.PasswordHash!, lockoutOnFailure: true);
            return new UserLoginResult(result.Succeeded, result.IsLockedOut, result.IsNotAllowed);
        }

        public async Task<AppUser?> GetUserByEmailAsync(string email)
        {
            return await _userManager.FindByEmailAsync(email);
        }

        public async Task<bool> CanRefreshSignInAsync(AppUser user)
        {
            return await _signInManager.CanSignInAsync(user)
                && !await _userManager.IsLockedOutAsync(user);
        }

        public async Task<AppUser?> GetUserByIdAsync(string id)
        {
            var user = await _userManager.FindByIdAsync(id);
            return user!;
        }

        public async Task<IEnumerable<AppUser?>> GetAllUsersAsync()
        {
            return await this._context.Users.ToListAsync();
        }

        public async Task<int> RemoveUserByEmail(string email)
        {
            var user = await _context.Users.FirstOrDefaultAsync(u => u.Email == email);

            _context.Users.Remove(user!);

            return await _context.SaveChangesAsync();
        }

        public async Task<List<Claim>> GetUserClaimsAsync(string email)
        {
            var user = await GetUserByEmailAsync(email);

            string? roleName = await _roleManager.GetUserRoleAsync(user!.Email!);

            List<Claim> claims =
                [
                    new Claim("FullName", user!.FullName!),
                    new Claim(ClaimTypes.Email, user!.Email!),
                    new Claim(ClaimTypes.NameIdentifier, user!.Id),
                    new Claim(ClaimTypes.Role, roleName!),
                    // Bearer validation rejects the token once the account stamp changes.
                    new Claim(SecurityStampHash.ClaimType, SecurityStampHash.Compute(user.SecurityStamp)),
                ];

            if (_demoRequestContext.IsDemo && !string.IsNullOrWhiteSpace(_demoRequestContext.SessionId))
            {
                claims.Add(new Claim(DemoSessionConstants.ClaimType, _demoRequestContext.SessionId));
            }

            return claims;
        }
        public async Task<bool> ChangePasswordAsync(AppUser user, string currentPassword, string newPassword)
        {
            var result = await _userManager.ChangePasswordAsync(user, currentPassword, newPassword);
            return result.Succeeded;
        }

        public async Task<bool> CheckPasswordAsync(AppUser user, string password)
        {
            return await _userManager.CheckPasswordAsync(user, password);
        }

        public async Task<string> GenerateEmailConfirmationTokenAsync(AppUser user)
        {
            return await _userManager.GenerateEmailConfirmationTokenAsync(user);
        }

        public async Task<bool> ConfirmEmailAsync(AppUser user, string token)
        {
            var result = await _userManager.ConfirmEmailAsync(user, token);
            return result.Succeeded;
        }

        public async Task<bool> UpdateUserAsync(string userId, string fullName, string? phoneNumber)
        {
            var user = await _userManager.FindByIdAsync(userId);
            if (user is null)
            {
                return false;
            }

            user.FullName = fullName;
            user.PhoneNumber = phoneNumber;

            var result = await _userManager.UpdateAsync(user);
            return result.Succeeded;
        }

        public async Task<bool> IsEmailInUseAsync(string email, string exceptUserId)
        {
            var normalizedEmail = _userManager.NormalizeEmail(email);
            var normalizedName = _userManager.NormalizeName(email);
            return await _context.Users.AsNoTracking().AnyAsync(user => user.Id != exceptUserId
                && (user.NormalizedEmail == normalizedEmail || user.NormalizedUserName == normalizedName));
        }

        public Task<string> GenerateChangeEmailTokenAsync(AppUser user, string newEmail) =>
            _userManager.GenerateChangeEmailTokenAsync(user, newEmail);

        public async Task<bool> ChangeEmailAndUserNameAsync(AppUser user, string newEmail, string token)
        {
            var changed = await _userManager.ChangeEmailAsync(user, newEmail, token);
            if (!changed.Succeeded)
            {
                return false;
            }

            var renamed = await _userManager.SetUserNameAsync(user, newEmail);
            return renamed.Succeeded;
        }
    }
}
