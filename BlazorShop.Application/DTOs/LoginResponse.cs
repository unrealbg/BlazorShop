namespace BlazorShop.Application.DTOs
{
    public record LoginResponse(bool Success = false, string Message = null!, string Token = null!, string RefreshToken = null!)
    {
        /// <summary>
        /// Set only after the password was verified for a sign-in-eligible account whose
        /// administrator requires a new password. No token or refresh credential is issued then.
        /// </summary>
        public bool RequiresPasswordChange { get; init; }

        /// <summary>Short-lived, single-use ticket for the required password change.</summary>
        public string? PasswordChangeTicket { get; init; }
    }
}
