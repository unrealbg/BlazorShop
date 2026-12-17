namespace BlazorShop.Infrastructure.Authentication
{
    using System.Security.Cryptography;
    using System.Text.Json;
    using System.Text.Json.Serialization;

    using BlazorShop.Application.Services.Contracts.Authentication;
    using BlazorShop.Application.Services.Contracts.Demo;
    using BlazorShop.Domain.Entities.Identity;

    using Microsoft.AspNetCore.DataProtection;

    /// <summary>
    /// Purpose-bound, time-limited Data Protection ticket for a required password change. It binds
    /// the user, the security-stamp hash at issuance (single use: completing the change rotates the
    /// stamp) and the demo scope (a demo ticket never works against the normal store or vice versa).
    /// The ticket value is a credential and is never logged.
    /// </summary>
    public sealed class PasswordChangeTicketService : IPasswordChangeTicketService
    {
        public const string Purpose = "BlazorShop.Authentication.RequiredPasswordChange.v1";

        public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

        private readonly ITimeLimitedDataProtector _protector;
        private readonly IDemoRequestContext _demoRequestContext;
        private readonly TimeProvider _timeProvider;

        public PasswordChangeTicketService(
            IDataProtectionProvider dataProtectionProvider,
            IDemoRequestContext demoRequestContext,
            TimeProvider timeProvider)
        {
            _protector = dataProtectionProvider.CreateProtector(Purpose).ToTimeLimitedDataProtector();
            _demoRequestContext = demoRequestContext;
            _timeProvider = timeProvider;
        }

        private string CurrentScope => _demoRequestContext.IsDemo ? _demoRequestContext.SessionId ?? string.Empty : string.Empty;

        public string Issue(AppUser user)
        {
            ArgumentNullException.ThrowIfNull(user);
            var payload = new TicketPayload(user.Id, SecurityStampHash.Compute(user.SecurityStamp), CurrentScope);
            return _protector.Protect(JsonSerializer.Serialize(payload), _timeProvider.GetUtcNow().Add(Lifetime));
        }

        public PasswordChangeTicket? Read(string? ticket)
        {
            if (string.IsNullOrWhiteSpace(ticket))
            {
                return null;
            }

            TicketPayload? payload;
            try
            {
                // Rejects tampered, foreign-purpose and expired tickets alike.
                payload = JsonSerializer.Deserialize<TicketPayload>(_protector.Unprotect(ticket, out _));
            }
            catch (Exception exception) when (exception is CryptographicException or FormatException or JsonException)
            {
                return null;
            }

            if (payload is null
                || string.IsNullOrWhiteSpace(payload.UserId)
                || string.IsNullOrWhiteSpace(payload.StampHash)
                || payload.DemoScope is null
                || !string.Equals(payload.DemoScope, CurrentScope, StringComparison.Ordinal))
            {
                return null;
            }

            return new PasswordChangeTicket(payload.UserId, payload.StampHash, payload.DemoScope);
        }

        public bool IsBoundTo(PasswordChangeTicket ticket, AppUser user)
        {
            ArgumentNullException.ThrowIfNull(ticket);
            ArgumentNullException.ThrowIfNull(user);
            return string.Equals(ticket.UserId, user.Id, StringComparison.Ordinal)
                && SecurityStampHash.Matches(ticket.SecurityStampHash, SecurityStampHash.Compute(user.SecurityStamp));
        }

        private sealed record TicketPayload(
            [property: JsonPropertyName("u")] string UserId,
            [property: JsonPropertyName("s")] string StampHash,
            [property: JsonPropertyName("d")] string DemoScope);
    }
}
