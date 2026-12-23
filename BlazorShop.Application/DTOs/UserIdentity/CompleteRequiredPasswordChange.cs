namespace BlazorShop.Application.DTOs.UserIdentity
{
    using System.ComponentModel.DataAnnotations;

    /// <summary>
    /// Completes a password change an administrator required. The ticket comes from the login
    /// response that verified the current password; the password fields follow <see cref="ChangePassword"/>.
    /// </summary>
    public class CompleteRequiredPasswordChange : ChangePassword
    {
        [Required]
        public string Ticket { get; set; } = string.Empty;
    }
}
