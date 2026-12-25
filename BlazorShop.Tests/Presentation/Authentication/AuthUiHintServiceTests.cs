namespace BlazorShop.Tests.Presentation.Authentication;

using System.Security.Claims;
using BlazorShop.Application.Options;
using BlazorShop.Application.Services.Contracts.Demo;
using BlazorShop.Tests.Presentation.Support;
using BlazorShop.Web.Authentication.Providers;
using BlazorShop.Web.Shared.CookieStorage.Contracts;
using Moq;
using Xunit;

public sealed class AuthUiHintServiceTests
{
    private const string Name = "blazorshop-auth-ui";

    private readonly Mock<IBrowserCookieStorageService> cookies = new();
    private readonly Mock<IAuthenticationSessionCoordinator> coordinator = new();
    private string? hint;
    private TimeSpan lifetime;

    public AuthUiHintServiceTests()
    {
        cookies.Setup(service => service.SetAsync(Name, It.IsAny<string>(), It.IsAny<TimeSpan>()))
            .Callback((string _, string value, TimeSpan written) => (hint, lifetime) = (value, written)).Returns(Task.CompletedTask);
        cookies.Setup(service => service.RemoveAsync(Name)).Callback(() => hint = null).Returns(Task.CompletedTask);
        coordinator.Setup(service => service.GetEpochAsync()).ReturnsAsync("epoch");
    }

    [Theory]
    [InlineData("user", "User")]
    [InlineData("admin", "Admin")]
    [InlineData("admin", "User", "Admin")]
    public async Task RestoredSession_WritesOnlyTheRole(string expected, params string[] roles)
    {
        using var service = Create(new TestAuthenticationStateProvider(WebComponentRenderer.State(roles)));

        await service.StartAsync();

        Assert.Equal(expected, hint);
        Assert.Equal(TimeSpan.FromDays(14), lifetime);
    }

    [Theory]
    [InlineData("user", "User")]
    [InlineData("admin", "Admin")]
    public async Task DemoSession_WritesAHintThatEndsWithTheDemo(string expected, string role)
    {
        var state = WebComponentRenderer.State(role);
        ((ClaimsIdentity)state.User.Identity!).AddClaim(new Claim(DemoSessionConstants.ClaimType, "demo-session-id"));
        using var service = Create(new TestAuthenticationStateProvider(state));

        await service.StartAsync();

        Assert.Equal(expected, hint);
        Assert.Equal(TimeSpan.FromMinutes(30), lifetime);
        Assert.Equal(new DemoOptions().LifetimeMinutes, lifetime.TotalMinutes);
    }

    [Fact]
    public async Task HintFollowsSignInAccountSwitchAndSignOut()
    {
        var provider = new TestAuthenticationStateProvider(WebComponentRenderer.State());
        hint = "admin";
        using var service = Create(provider);

        await service.StartAsync();
        Assert.Null(hint);

        provider.Change(WebComponentRenderer.State("User"));
        Assert.Equal("user", hint);
        provider.Change(WebComponentRenderer.State("Admin"));
        Assert.Equal("admin", hint);
        provider.Change(WebComponentRenderer.State());
        Assert.Null(hint);
    }

    [Theory]
    [InlineData(true, "user")]
    [InlineData(false, null)]
    public async Task AnonymousTab_KeepsTheHintOnlyWhileAnotherTabIsSignedIn(bool signedInElsewhere, string? expected)
    {
        coordinator.Setup(service => service.IsSignedInAsync("epoch")).ReturnsAsync(signedInElsewhere);
        hint = "user";
        using var service = Create(new TestAuthenticationStateProvider(WebComponentRenderer.State()));

        await service.StartAsync();

        Assert.Equal(expected, hint);
    }

    [Fact]
    public async Task UnavailableCoordination_StillRemovesTheHint()
    {
        coordinator.Setup(service => service.GetEpochAsync()).ThrowsAsync(new InvalidOperationException());
        hint = "user";
        using var service = Create(new TestAuthenticationStateProvider(WebComponentRenderer.State()));

        await service.StartAsync();

        Assert.Null(hint);
    }

    [Fact]
    public async Task CookieFailure_DoesNotReachTheSessionCode_AndTheNextChangeIsStillWritten()
    {
        var provider = new TestAuthenticationStateProvider(WebComponentRenderer.State("User"));
        cookies.SetupSequence(service => service.SetAsync(Name, "user", TimeSpan.FromDays(14))).ThrowsAsync(new InvalidOperationException());
        using var service = Create(provider);

        await service.StartAsync();
        provider.Change(WebComponentRenderer.State("Admin"));

        Assert.Equal("admin", hint);
    }

    private AuthUiHintService Create(TestAuthenticationStateProvider provider) => new(provider, cookies.Object, coordinator.Object);
}
