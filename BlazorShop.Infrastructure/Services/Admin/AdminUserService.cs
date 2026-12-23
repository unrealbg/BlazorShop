namespace BlazorShop.Infrastructure.Services.Admin
{
    using System.Buffers.Binary;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.Json;

    using BlazorShop.Application.DTOs;
    using BlazorShop.Application.DTOs.Admin.Audit;
    using BlazorShop.Application.DTOs.Admin.Users;
    using BlazorShop.Application.Services.Contracts.Admin;
    using BlazorShop.Application.Services.Contracts.Authentication;
    using BlazorShop.Application.Services.Contracts.Demo;
    using BlazorShop.Domain.Contracts;
    using BlazorShop.Domain.Contracts.Authentication;
    using BlazorShop.Domain.Entities.Identity;
    using BlazorShop.Infrastructure.Data;

    using Microsoft.AspNetCore.Identity;
    using Microsoft.EntityFrameworkCore;

    public class AdminUserService : IAdminUserService
    {
        private const string AdminRoleName = "Admin";
        private const string LastAdminGuardLockPrefix = "blazorshop:last-admin-guard:";

        /// <summary>Tags the guard's active-admin query in the SQL it sends.</summary>
        public const string LastAdminGuardQueryTag = "blazorshop:last-admin-guard";

        private readonly UserManager<AppUser> _userManager;
        private readonly RoleManager<IdentityRole> _roleManager;
        private readonly AppDbContext _db;
        private readonly IAdminAuditService _auditService;
        private readonly IAppTokenManager _tokenManager;
        private readonly IAccessTokenValidationCache _accessTokenValidationCache;
        private readonly IDemoRequestContext? _demoRequestContext;

        public AdminUserService(
            UserManager<AppUser> userManager,
            RoleManager<IdentityRole> roleManager,
            AppDbContext db,
            IAdminAuditService auditService,
            IAppTokenManager tokenManager,
            IAccessTokenValidationCache accessTokenValidationCache,
            IDemoRequestContext? demoRequestContext = null)
        {
            _userManager = userManager;
            _roleManager = roleManager;
            _db = db;
            _auditService = auditService;
            _tokenManager = tokenManager;
            _accessTokenValidationCache = accessTokenValidationCache;
            _demoRequestContext = demoRequestContext;
        }

        public async Task<PagedResult<AdminUserListItemDto>> GetUsersAsync(AdminUserQueryDto query)
        {
            ArgumentNullException.ThrowIfNull(query);

            var pageNumber = Math.Max(1, query.PageNumber);
            var pageSize = Math.Clamp(query.PageSize, 1, 100);
            var now = DateTimeOffset.UtcNow;
            var users = _userManager.Users.AsNoTracking().AsQueryable();

            if (!string.IsNullOrWhiteSpace(query.SearchTerm))
            {
                var search = query.SearchTerm.Trim().ToLowerInvariant();
                users = users.Where(user =>
                    (user.Email != null && user.Email.ToLower().Contains(search)) ||
                    (user.UserName != null && user.UserName.ToLower().Contains(search)) ||
                    user.FullName.ToLower().Contains(search));
            }

            if (query.Locked.HasValue)
            {
                users = query.Locked.Value
                    ? users.Where(user => user.LockoutEnd.HasValue && user.LockoutEnd.Value > now)
                    : users.Where(user => !user.LockoutEnd.HasValue || user.LockoutEnd.Value <= now);
            }

            if (!string.IsNullOrWhiteSpace(query.Role))
            {
                var role = await ResolveRoleNameAsync(query.Role);
                if (role is null)
                {
                    return new PagedResult<AdminUserListItemDto>
                    {
                        Items = Array.Empty<AdminUserListItemDto>(),
                        PageNumber = pageNumber,
                        PageSize = pageSize,
                        TotalCount = 0,
                    };
                }

                var usersInRole = await _userManager.GetUsersInRoleAsync(role);
                var ids = usersInRole.Select(user => user.Id).ToArray();
                users = users.Where(user => ids.Contains(user.Id));
            }

            var total = await users.CountAsync();
            var page = await users
                .OrderByDescending(user => user.CreatedOn)
                .ThenBy(user => user.Email)
                .Skip(PageWindow.GetSkip(pageNumber, pageSize))
                .Take(pageSize)
                .ToListAsync();

            var items = new List<AdminUserListItemDto>();
            foreach (var user in page)
            {
                items.Add(await MapListItemAsync(user));
            }

            return new PagedResult<AdminUserListItemDto>
            {
                Items = items,
                PageNumber = pageNumber,
                PageSize = pageSize,
                TotalCount = total,
            };
        }

        public async Task<IReadOnlyList<string>> GetRolesAsync()
        {
            return await _roleManager.Roles
                .AsNoTracking()
                .OrderBy(role => role.Name)
                .Select(role => role.Name!)
                .ToListAsync();
        }

        public async Task<ServiceResponse<AdminUserDetailsDto>> GetByIdAsync(string id)
        {
            var user = await FindUserAsync(id);
            return user is null
                ? Failure("User not found.", ServiceResponseType.NotFound)
                : Success(await MapDetailsAsync(user), "User retrieved successfully.");
        }

        public async Task<ServiceResponse<AdminUserDetailsDto>> UpdateRolesAsync(string id, UpdateUserRolesDto request, string? currentAdminUserId)
        {
            ArgumentNullException.ThrowIfNull(request);

            var write = await RunGuardedWriteAsync(async () =>
            {
                var user = await FindUserAsync(id);
                if (user is null)
                {
                    return GuardedWrite.Refused(Failure("User not found.", ServiceResponseType.NotFound));
                }

                var desiredRoles = await NormalizeRolesAsync(request.Roles);
                if (!desiredRoles.Success)
                {
                    return GuardedWrite.Refused(Failure(desiredRoles.Message, ServiceResponseType.ValidationError));
                }

                var currentRoles = await _userManager.GetRolesAsync(user);
                var removingAdmin = currentRoles.Contains(AdminRoleName, StringComparer.OrdinalIgnoreCase) &&
                                    !desiredRoles.Roles.Contains(AdminRoleName, StringComparer.OrdinalIgnoreCase);

                if (removingAdmin && string.Equals(user.Id, currentAdminUserId, StringComparison.Ordinal))
                {
                    return GuardedWrite.Refused(Failure("You cannot remove your own Admin role.", ServiceResponseType.Conflict));
                }

                if (removingAdmin && !await HasAnotherActiveAdminAsync(user.Id))
                {
                    return GuardedWrite.Refused(Failure("Cannot remove the last Admin role from the system.", ServiceResponseType.Conflict));
                }

                var rolesToRemove = currentRoles.Except(desiredRoles.Roles, StringComparer.OrdinalIgnoreCase).ToArray();
                var rolesToAdd = desiredRoles.Roles.Except(currentRoles, StringComparer.OrdinalIgnoreCase).ToArray();

                if (rolesToRemove.Length > 0)
                {
                    var removeResult = await _userManager.RemoveFromRolesAsync(user, rolesToRemove);
                    if (!removeResult.Succeeded)
                    {
                        return GuardedWrite.Refused(Failure(IdentityErrors(removeResult), ServiceResponseType.Failure));
                    }
                }

                if (rolesToAdd.Length > 0)
                {
                    var addResult = await _userManager.AddToRolesAsync(user, rolesToAdd);
                    if (!addResult.Succeeded)
                    {
                        return GuardedWrite.Refused(Failure(IdentityErrors(addResult), ServiceResponseType.Failure));
                    }
                }

                // Roles are carried in access JWTs: every session must sign in again to get them.
                var endSessions = rolesToRemove.Length > 0 || rolesToAdd.Length > 0;
                if (endSessions)
                {
                    var stampRotated = await _userManager.UpdateSecurityStampAsync(user);
                    if (!stampRotated.Succeeded)
                    {
                        return GuardedWrite.Refused(Failure(IdentityErrors(stampRotated), ServiceResponseType.Failure));
                    }
                }

                return new GuardedWrite(user, null, endSessions, new { PreviousRoles = currentRoles, Roles = desiredRoles.Roles });
            });

            if (write.Failure is not null)
            {
                return write.Failure;
            }

            var updated = write.User!;
            if (write.EndSessions)
            {
                await RevokeSessionsAsync(updated.Id);
            }

            await LogAsync("AdminUser.RolesUpdated", updated.Id, $"Roles updated for {DisplayName(updated)}.", write.AuditMetadata);
            return Success(await MapDetailsAsync(updated), "User roles updated successfully.");
        }

        public async Task<ServiceResponse<AdminUserDetailsDto>> LockAsync(string id, UserLockRequestDto request, string? currentAdminUserId)
        {
            ArgumentNullException.ThrowIfNull(request);

            var write = await RunGuardedWriteAsync(async () =>
            {
                var user = await FindUserAsync(id);
                if (user is null)
                {
                    return GuardedWrite.Refused(Failure("User not found.", ServiceResponseType.NotFound));
                }

                if (string.Equals(user.Id, currentAdminUserId, StringComparison.Ordinal))
                {
                    return GuardedWrite.Refused(Failure("You cannot lock your own account.", ServiceResponseType.Conflict));
                }

                var lockoutEnd = request.LockoutEnd ?? DateTimeOffset.UtcNow.AddYears(100);
                if (lockoutEnd <= DateTimeOffset.UtcNow)
                {
                    return GuardedWrite.Refused(Failure("Lockout end must be in the future.", ServiceResponseType.ValidationError));
                }

                if (await IsAdminAsync(user) && !await HasAnotherActiveAdminAsync(user.Id))
                {
                    return GuardedWrite.Refused(Failure("Cannot lock the last Admin account.", ServiceResponseType.Conflict));
                }

                user.LockoutEnabled = true;
                var result = await _userManager.SetLockoutEndDateAsync(user, lockoutEnd);
                if (!result.Succeeded)
                {
                    return GuardedWrite.Refused(Failure(IdentityErrors(result), ServiceResponseType.Failure));
                }

                var stampRotated = await _userManager.UpdateSecurityStampAsync(user);
                if (!stampRotated.Succeeded)
                {
                    return GuardedWrite.Refused(Failure(IdentityErrors(stampRotated), ServiceResponseType.Failure));
                }

                return new GuardedWrite(user, null, true, new { lockoutEnd, request.Reason });
            });

            if (write.Failure is not null)
            {
                return write.Failure;
            }

            var locked = write.User!;
            await RevokeSessionsAsync(locked.Id);
            await LogAsync("AdminUser.Locked", locked.Id, $"User {DisplayName(locked)} locked.", write.AuditMetadata);
            return Success(await MapDetailsAsync(locked), "User locked successfully.");
        }

        public async Task<ServiceResponse<AdminUserDetailsDto>> UnlockAsync(string id)
        {
            var user = await FindUserAsync(id);
            if (user is null)
            {
                return Failure("User not found.", ServiceResponseType.NotFound);
            }

            var result = await _userManager.SetLockoutEndDateAsync(user, null);
            if (!result.Succeeded)
            {
                return Failure(IdentityErrors(result), ServiceResponseType.Failure);
            }

            await _userManager.ResetAccessFailedCountAsync(user);
            // Do not keep serving a cached "locked" state: a fresh sign-in must work at once.
            _accessTokenValidationCache.Evict(user.Id);
            await LogAsync("AdminUser.Unlocked", user.Id, $"User {DisplayName(user)} unlocked.", null);
            return Success(await MapDetailsAsync(user), "User unlocked successfully.");
        }

        public async Task<ServiceResponse<AdminUserDetailsDto>> ConfirmEmailAsync(string id)
        {
            var user = await FindUserAsync(id);
            if (user is null)
            {
                return Failure("User not found.", ServiceResponseType.NotFound);
            }

            if (!user.EmailConfirmed)
            {
                user.EmailConfirmed = true;
                var result = await _userManager.UpdateAsync(user);
                if (!result.Succeeded)
                {
                    return Failure(IdentityErrors(result), ServiceResponseType.Failure);
                }
            }

            await LogAsync("AdminUser.EmailConfirmed", user.Id, $"Email confirmed for {DisplayName(user)}.", null);
            return Success(await MapDetailsAsync(user), "User email confirmed successfully.");
        }

        public async Task<ServiceResponse<AdminUserDetailsDto>> RequirePasswordChangeAsync(string id)
        {
            var user = await FindUserAsync(id);
            if (user is null)
            {
                return Failure("User not found.", ServiceResponseType.NotFound);
            }

            // The flag and the rotated stamp are persisted in one update, so no active session
            // can keep working around the required password change.
            user.RequirePasswordChange = true;
            var result = await EndAllSessionsAsync(user);
            if (!result.Succeeded)
            {
                return Failure(IdentityErrors(result), ServiceResponseType.Failure);
            }

            await LogAsync("AdminUser.PasswordChangeRequired", user.Id, $"Password change required for {DisplayName(user)}.", null);
            return Success(await MapDetailsAsync(user), "User will be required to change password.");
        }

        public async Task<ServiceResponse<AdminUserDetailsDto>> DeactivateAsync(string id, string? currentAdminUserId)
        {
            var write = await RunGuardedWriteAsync(async () =>
            {
                var user = await FindUserAsync(id);
                if (user is null)
                {
                    return GuardedWrite.Refused(Failure("User not found.", ServiceResponseType.NotFound));
                }

                if (string.Equals(user.Id, currentAdminUserId, StringComparison.Ordinal))
                {
                    return GuardedWrite.Refused(Failure("You cannot deactivate your own account.", ServiceResponseType.Conflict));
                }

                if (await IsAdminAsync(user) && !await HasAnotherActiveAdminAsync(user.Id))
                {
                    return GuardedWrite.Refused(Failure("Cannot deactivate the last Admin account.", ServiceResponseType.Conflict));
                }

                user.LockoutEnabled = true;
                user.RequirePasswordChange = true;
                user.LockoutEnd = DateTimeOffset.UtcNow.AddYears(100);
                // Persists the lockout fields together with the rotated stamp in one update.
                var result = await _userManager.UpdateSecurityStampAsync(user);
                if (!result.Succeeded)
                {
                    return GuardedWrite.Refused(Failure(IdentityErrors(result), ServiceResponseType.Failure));
                }

                return new GuardedWrite(user, null, true, null);
            });

            if (write.Failure is not null)
            {
                return write.Failure;
            }

            var deactivated = write.User!;
            await RevokeSessionsAsync(deactivated.Id);
            await LogAsync("AdminUser.Deactivated", deactivated.Id, $"User {DisplayName(deactivated)} deactivated.", null);
            return Success(await MapDetailsAsync(deactivated), "User deactivated successfully.");
        }

        /// <summary>
        /// Deterministic advisory-lock key shared by every operation that can take an active admin
        /// away (demote, lock, deactivate), scoped by demo workspace so demo sessions never contend
        /// with each other or with the normal store.
        /// </summary>
        public static long LastAdminGuardLockKey(string demoScope)
        {
            ArgumentNullException.ThrowIfNull(demoScope);
            var digest = SHA256.HashData(Encoding.UTF8.GetBytes($"{LastAdminGuardLockPrefix}{demoScope}"));
            return BinaryPrimitives.ReadInt64BigEndian(digest);
        }

        // The security stamp is the single invalidation version for access JWTs and refresh
        // tokens: rotate it (persisting any pending changes to the user), then end the sessions.
        private async Task<IdentityResult> EndAllSessionsAsync(AppUser user)
        {
            var result = await _userManager.UpdateSecurityStampAsync(user);
            if (!result.Succeeded)
            {
                return result;
            }

            await RevokeSessionsAsync(user.Id);
            return result;
        }

        // Revokes every refresh family and drops this instance's cached account state so old JWTs
        // fail immediately. Runs only after the stamp rotation has been saved (and committed).
        private async Task RevokeSessionsAsync(string userId)
        {
            await _tokenManager.RevokeUserRefreshTokensAsync(userId);
            _accessTokenValidationCache.Evict(userId);
        }

        // The last-admin guard and the write it protects commit as one unit. On PostgreSQL they run
        // in one transaction under an advisory lock shared by every admin-removing operation of the
        // workspace, so concurrent demote/lock/deactivate requests check the remaining active admins
        // one at a time and can never leave the system without one. Refresh-token revocation, cache
        // eviction and the audit entry run after the commit: RevokeUserRefreshTokensAsync opens its
        // own execution strategy and transaction, which must not nest inside this one.
        private async Task<GuardedWrite> RunGuardedWriteAsync(Func<Task<GuardedWrite>> write)
        {
            if (!_db.Database.IsNpgsql())
            {
                return await write();
            }

            var lockKey = LastAdminGuardLockKey(CurrentDemoScope());
            return await _db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                try
                {
                    await using var transaction = await _db.Database.BeginTransactionAsync();
                    await _db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({lockKey})");
                    var result = await write();
                    if (result.Failure is null)
                    {
                        await transaction.CommitAsync();
                        return result;
                    }

                    await transaction.RollbackAsync();
                    _db.ChangeTracker.Clear();
                    return result;
                }
                catch
                {
                    // A retried attempt must start from the database, not from this attempt's edits.
                    _db.ChangeTracker.Clear();
                    throw;
                }
            });
        }

        private string CurrentDemoScope()
        {
            return _demoRequestContext is { IsDemo: true } ? _demoRequestContext.SessionId ?? string.Empty : string.Empty;
        }

        private async Task<AppUser?> FindUserAsync(string id)
        {
            return string.IsNullOrWhiteSpace(id) ? null : await _userManager.FindByIdAsync(id);
        }

        private async Task<bool> IsAdminAsync(AppUser user)
        {
            var roles = await _userManager.GetRolesAsync(user);
            return roles.Contains(AdminRoleName, StringComparer.OrdinalIgnoreCase);
        }

        // An active admin is one who could still sign in: in the Admin role, not locked out
        // (Identity's rule: lockout disabled, no end, or an end already passed) and confirmed when
        // sign-in requires it, as CanRefreshSignInAsync decides. Always read from the database.
        private async Task<bool> HasAnotherActiveAdminAsync(string excludedUserId)
        {
            var now = DateTimeOffset.UtcNow;
            var signIn = _userManager.Options.SignIn;
            var requireConfirmedEmail = signIn.RequireConfirmedEmail || signIn.RequireConfirmedAccount;
            var requireConfirmedPhone = signIn.RequireConfirmedPhoneNumber;
            var adminRoleName = _userManager.NormalizeName(AdminRoleName);
            var adminRoleIds = _db.Roles.Where(role => role.NormalizedName == adminRoleName).Select(role => role.Id);

            return await _db.Users
                .AsNoTracking()
                .TagWith(LastAdminGuardQueryTag)
                .Where(user => user.Id != excludedUserId
                    && _db.UserRoles.Any(userRole => userRole.UserId == user.Id && adminRoleIds.Contains(userRole.RoleId))
                    && (!user.LockoutEnabled || !user.LockoutEnd.HasValue || user.LockoutEnd.Value < now)
                    && (!requireConfirmedEmail || user.EmailConfirmed)
                    && (!requireConfirmedPhone || user.PhoneNumberConfirmed))
                .AnyAsync();
        }

        private async Task<(bool Success, IReadOnlyList<string> Roles, string Message)> NormalizeRolesAsync(IReadOnlyList<string> roles)
        {
            var requestedRoles = roles
                .Where(role => !string.IsNullOrWhiteSpace(role))
                .Select(role => role.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (requestedRoles.Length == 0)
            {
                return (false, Array.Empty<string>(), "At least one role is required.");
            }

            var availableRoles = await _roleManager.Roles.AsNoTracking().Select(role => role.Name!).ToListAsync();
            var normalizedRoles = new List<string>();
            foreach (var requestedRole in requestedRoles)
            {
                var role = availableRoles.FirstOrDefault(availableRole => string.Equals(availableRole, requestedRole, StringComparison.OrdinalIgnoreCase));
                if (role is null)
                {
                    return (false, Array.Empty<string>(), $"Role '{requestedRole}' does not exist.");
                }

                normalizedRoles.Add(role);
            }

            return (true, normalizedRoles, string.Empty);
        }

        private async Task<string?> ResolveRoleNameAsync(string role)
        {
            var roles = await _roleManager.Roles.AsNoTracking().Select(item => item.Name!).ToListAsync();
            return roles.FirstOrDefault(item => string.Equals(item, role.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        private async Task<AdminUserListItemDto> MapListItemAsync(AppUser user)
        {
            var roles = await _userManager.GetRolesAsync(user);
            return new AdminUserListItemDto
            {
                Id = user.Id,
                Email = user.Email,
                UserName = user.UserName,
                FullName = user.FullName,
                Roles = roles.OrderBy(role => role).ToArray(),
                EmailConfirmed = user.EmailConfirmed,
                IsLocked = user.LockoutEnd.HasValue && user.LockoutEnd.Value > DateTimeOffset.UtcNow,
                LockoutEnd = user.LockoutEnd,
                RequirePasswordChange = user.RequirePasswordChange,
                CreatedOn = user.CreatedOn,
            };
        }

        private async Task<AdminUserDetailsDto> MapDetailsAsync(AppUser user)
        {
            var item = await MapListItemAsync(user);
            return new AdminUserDetailsDto
            {
                Id = item.Id,
                Email = item.Email,
                UserName = item.UserName,
                FullName = item.FullName,
                Roles = item.Roles,
                EmailConfirmed = item.EmailConfirmed,
                IsLocked = item.IsLocked,
                LockoutEnd = item.LockoutEnd,
                RequirePasswordChange = item.RequirePasswordChange,
                CreatedOn = item.CreatedOn,
                PhoneNumber = user.PhoneNumber,
                LockoutEnabled = user.LockoutEnabled,
                AccessFailedCount = user.AccessFailedCount,
            };
        }

        private async Task LogAsync(string action, string entityId, string summary, object? metadata)
        {
            await _auditService.LogAsync(new CreateAdminAuditLogDto
            {
                Action = action,
                EntityType = "User",
                EntityId = entityId,
                Summary = summary,
                MetadataJson = metadata is null ? null : JsonSerializer.Serialize(metadata),
            });
        }

        private static string DisplayName(AppUser user)
        {
            return string.IsNullOrWhiteSpace(user.Email) ? user.Id : user.Email;
        }

        private static string IdentityErrors(IdentityResult result)
        {
            var errors = result.Errors.Select(error => error.Description).Where(error => !string.IsNullOrWhiteSpace(error)).ToArray();
            return errors.Length == 0 ? "Identity operation failed." : string.Join(" ", errors);
        }

        private static ServiceResponse<AdminUserDetailsDto> Success(AdminUserDetailsDto payload, string message)
        {
            return new ServiceResponse<AdminUserDetailsDto>(true, message)
            {
                Payload = payload,
                ResponseType = ServiceResponseType.Success,
            };
        }

        private static ServiceResponse<AdminUserDetailsDto> Failure(string message, ServiceResponseType responseType)
        {
            return new ServiceResponse<AdminUserDetailsDto>(false, message)
            {
                ResponseType = responseType,
            };
        }

        private sealed record GuardedWrite(
            AppUser? User,
            ServiceResponse<AdminUserDetailsDto>? Failure,
            bool EndSessions,
            object? AuditMetadata)
        {
            public static GuardedWrite Refused(ServiceResponse<AdminUserDetailsDto> failure) => new(null, failure, false, null);
        }
    }
}
