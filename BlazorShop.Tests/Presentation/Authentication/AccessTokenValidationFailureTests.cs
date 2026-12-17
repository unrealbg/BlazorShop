namespace BlazorShop.Tests.Presentation.Authentication
{
    using System.Net;
    using System.Net.Http.Headers;
    using System.Security.Claims;
    using System.Security.Cryptography;

    using BlazorShop.Application.Options;
    using BlazorShop.Application.Services.Contracts.Demo;
    using BlazorShop.Application.Services.Contracts.Logging;
    using BlazorShop.Infrastructure;
    using BlazorShop.Infrastructure.Authentication;
    using BlazorShop.Infrastructure.Demo;
    using BlazorShop.Infrastructure.ExceptionsMiddleware;
    using BlazorShop.Infrastructure.Repositories.Authentication;
    using BlazorShop.Infrastructure.Services;

    using Microsoft.AspNetCore.Authentication.JwtBearer;
    using Microsoft.AspNetCore.Builder;
    using Microsoft.AspNetCore.Hosting;
    using Microsoft.AspNetCore.Http;
    using Microsoft.AspNetCore.TestHost;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;

    using Xunit;

    /// <summary>
    /// A failed account lookup during bearer validation must not authenticate the request, and it
    /// must not look like a revoked token either: a 401 would make every client drop its session
    /// on a transient database error. The exception reaches the exception middleware (HTTP 500).
    /// </summary>
    public sealed class AccessTokenValidationFailureTests
    {
        [Theory]
        [InlineData("database")]
        [InlineData("unexpected")]
        public async Task AccountLookupFailure_FailsClosedWith500_NotUnauthorized(string failure)
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["JWT:Key"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)),
                ["JWT:Issuer"] = "failure-issuer",
                ["JWT:Audience"] = "failure-audience",
            }).Build();
            var registrations = new ServiceCollection();
            registrations.AddLogging();
            registrations.AddSingleton<IConfiguration>(configuration);
            registrations.AddInfrastructure(configuration);
            await using var provider = registrations.BuildServiceProvider();
            var production = provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>().Get(JwtBearerDefaults.AuthenticationScheme);

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            var demo = new DemoRequestContext();
            builder.Services.AddSingleton<IOptions<DemoOptions>>(Options.Create(new DemoOptions { Enabled = false }));
            builder.Services.AddSingleton(demo);
            builder.Services.AddSingleton<IDemoRequestContext>(demo);
            builder.Services.AddScoped(typeof(IAppLogger<>), typeof(LoggerAdapter<>));
            builder.Services.AddSingleton<IAccessTokenValidator>(new ThrowingValidator(failure == "database"
                ? new Npgsql.NpgsqlException("Synthetic transient database failure.")
                : new InvalidOperationException("Synthetic lookup failure.")));
            builder.Services.AddAuthorization();
            builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(bearer =>
            {
                bearer.TokenValidationParameters = production.TokenValidationParameters.Clone();
                bearer.Events = production.Events;
                bearer.MapInboundClaims = production.MapInboundClaims;
            });
            await using var app = builder.Build();
            var endpointCalls = 0;
            app.UseMiddleware<ExceptionHandlingMiddleware>();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapGet("/protected", () =>
            {
                endpointCalls++;
                return Results.NoContent();
            }).RequireAuthorization();
            await app.StartAsync();
            using var client = app.GetTestClient();
            var token = new AppTokenManager(null!, configuration, null!).GenerateAccessToken(
            [
                new Claim(ClaimTypes.NameIdentifier, "user-1"),
                new Claim(ClaimTypes.Role, "User"),
                new Claim(SecurityStampHash.ClaimType, SecurityStampHash.Compute("stamp")),
            ]);
            using var request = new HttpRequestMessage(HttpMethod.Get, "/protected");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var response = await client.SendAsync(request);

            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            Assert.Equal(0, endpointCalls);
        }

        private sealed class ThrowingValidator(Exception exception) : IAccessTokenValidator
        {
            public Task<string?> ValidateAsync(ClaimsPrincipal principal, CancellationToken cancellationToken = default) =>
                Task.FromException<string?>(exception);
        }
    }
}
