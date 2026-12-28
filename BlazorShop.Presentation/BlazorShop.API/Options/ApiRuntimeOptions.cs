namespace BlazorShop.API.Options
{
    public sealed class ApiRuntimeOptions
    {
        public const string SectionName = "Runtime";

        public ApiCorsOptions Cors { get; set; } = new();

        public ApiForwardedHeadersOptions ForwardedHeaders { get; set; } = new();

        public ApiHealthEndpointOptions Health { get; set; } = new();

        public ApiSecurityOptions Security { get; set; } = new();

        public PublicApiRateLimitingOptions RateLimiting { get; set; } = new();
    }

    public sealed class ApiCorsOptions
    {
        public string[] AllowedOrigins { get; set; } = [];
    }

    public sealed class ApiForwardedHeadersOptions
    {
        public bool Enabled { get; set; }

        public string[] KnownProxies { get; set; } = [];

        public string[] KnownNetworks { get; set; } = [];

        public int? ForwardLimit { get; set; } = 1;
    }

    public sealed class ApiHealthEndpointOptions
    {
        public bool ExposeInProduction { get; set; }

        public string ReadyPath { get; set; } = "/health";

        public string LivePath { get; set; } = "/alive";
    }

    public sealed class ApiSecurityOptions
    {
        public bool EnableHsts { get; set; } = true;

        public bool EnableHttpsRedirection { get; set; } = true;

        public string RefreshTokenCookieName { get; set; } = "__Host-blazorshop-refresh";

        public string RefreshTokenCookieSameSite { get; set; } = "Strict";

        public int RefreshTokenLifetimeDays { get; set; } = 14;

        /// <summary>
        /// Absolute lifetime of a refresh-token family from its first login, regardless of rotation.
        /// </summary>
        public int RefreshTokenFamilyLifetimeDays { get; set; } = 30;

        /// <summary>
        /// Lifetime of an access JWT. Account changes also invalidate it immediately through the
        /// security-stamp check, so the lifetime only bounds a token that is never revoked.
        /// </summary>
        public int AccessTokenLifetimeMinutes { get; set; } = 15;
    }

    public sealed class PublicApiRateLimitingOptions
    {
        public bool Enabled { get; set; } = true;

        public int PermitLimit { get; set; } = 60;

        public int WindowSeconds { get; set; } = 60;

        public int QueueLimit { get; set; }

        public AuthEndpointRateLimitingOptions Auth { get; set; } = new();

        /// <summary>
        /// Per-user limits for authenticated mutations, keyed by user and demo workspace instead of
        /// by IP. They share the Enabled switch above.
        /// </summary>
        public UserRateLimitingOptions User { get; set; } = new();

        /// <summary>
        /// Per-visitor limit for public reads made by the server-rendered storefront, which would
        /// otherwise put all its visitors into the one bucket of its own address.
        /// </summary>
        public StorefrontRateLimitingOptions Storefront { get; set; } = new();
    }

    public sealed class StorefrontRateLimitingOptions
    {
        /// <summary>
        /// The storefront's host name on the private network. Only a connection from one of its
        /// addresses may name a visitor. Empty turns the per-visitor buckets off.
        /// </summary>
        public string HostName { get; set; } = "storefront";

        /// <summary>
        /// API reads per visitor. One page needs about three, and the cart one per distinct product.
        /// </summary>
        public int PermitLimit { get; set; } = 300;

        public int WindowSeconds { get; set; } = 60;

        public bool IsValid() => PermitLimit > 0 && WindowSeconds > 0;
    }

    public sealed class UserRateLimitingOptions
    {
        public UserRateLimitPolicyOptions Checkout { get; set; } = new() { PermitLimit = 10, WindowSeconds = 60 };

        public UserRateLimitPolicyOptions Credential { get; set; } = new() { PermitLimit = 5, WindowSeconds = 60 };

        public UserRateLimitPolicyOptions Upload { get; set; } = new() { PermitLimit = 20, WindowSeconds = 60 };
    }

    public sealed class UserRateLimitPolicyOptions
    {
        public int PermitLimit { get; set; }

        public int WindowSeconds { get; set; }

        public bool IsValid() => PermitLimit > 0 && WindowSeconds > 0;
    }

    public sealed class AuthEndpointRateLimitingOptions
    {
        public int PermitLimit { get; set; } = 5;

        public int WindowSeconds { get; set; } = 60;

        public int QueueLimit { get; set; }
    }
}