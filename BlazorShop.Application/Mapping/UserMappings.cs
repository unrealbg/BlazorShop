namespace BlazorShop.Application.Mapping
{
    using System.Diagnostics.CodeAnalysis;

    using BlazorShop.Application.DTOs.UserIdentity;
    using BlazorShop.Domain.Entities.Identity;

    /// <summary>Passwords are never mapped; the caller decides where they go.</summary>
    public static class UserMappings
    {
        [return: NotNullIfNotNull(nameof(source))]
        public static AppUser? ToAppUser(this CreateUser? source)
        {
            return source is null ? null : new AppUser { Email = source.Email, FullName = source.FullName };
        }

        [return: NotNullIfNotNull(nameof(source))]
        public static AppUser? ToAppUser(this LoginUser? source)
        {
            return source is null ? null : new AppUser { Email = source.Email };
        }
    }
}
