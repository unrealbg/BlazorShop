namespace BlazorShop.Web.Shared.Models
{
    public record LoginResponse(bool Success = false, string Message = null!, string Token = null!)
    {
        public bool RequiresPasswordChange { get; init; }

        /// <summary>Single-use ticket for a required password change. Keep it in memory only.</summary>
        public string? PasswordChangeTicket { get; init; }
    }
}
