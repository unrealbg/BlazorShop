namespace BlazorShop.Tests.Presentation.Authentication;

using BlazorShop.Tests.Presentation.Support;
using BlazorShop.Web.Authentication.Components;
using BlazorShop.Web.Authentication.Providers;
using BlazorShop.Web.Shared.CookieStorage.Contracts;
using BlazorShop.Web.Shared.Models;
using BlazorShop.Web.Shared.Services.Contracts;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

public sealed class LoginLogoutRenderingTests
{
    private readonly RecordingNavigationManager navigation = new();

    [Theory]
    [InlineData(null, "User", "/account")]
    [InlineData("account/checkout", "User", "/account/checkout")]
    [InlineData("admin/orders", "User", "/account")]
    [InlineData(null, "Admin", "/admin")]
    [InlineData("admin/orders", "Admin", "/admin/orders")]
    [InlineData("\\evil.example", "User", "/account")]
    [InlineData("authentication/logout", "Admin", "/admin")]
    public async Task Login_WhenAlreadySignedIn_RedirectsOnceAndNeverShowsTheForm(string? route, string role, string expected)
    {
        await using var renderer = CreateLoginRenderer(role);

        var html = await renderer.RenderAsync<Login>((nameof(Login.Route), route));

        Assert.Equal((expected, true), Assert.Single(navigation.Navigations));
        Assert.DoesNotContain("<form", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Customer demo", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Login_WhenSignedOut_ShowsTheForm()
    {
        await using var renderer = CreateLoginRenderer();

        var html = await renderer.RenderAsync<Login>((nameof(Login.Route), "account"));

        Assert.Empty(navigation.Navigations);
        Assert.Contains("<form", html, StringComparison.Ordinal);
        Assert.Contains("Customer demo", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Checking your session", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Logout_RemovesTheCartAfterTheSignOut_AndAlwaysReachesTheSignInPage(bool confirmed, bool cookieFails)
    {
        var steps = new List<string>();
        var authentication = new Mock<IAuthenticationService>();
        authentication.Setup(service => service.Logout()).Callback(() => steps.Add("logout")).ReturnsAsync(new ServiceResponse(confirmed, string.Empty));
        var coordinator = new Mock<IAuthenticationSessionCoordinator>();
        coordinator.Setup(service => service.RunAsync("logout", It.IsAny<Func<Task>>(), null))
            .Returns(async (string _, Func<Task> action, Func<Task>? _) => { await action(); return true; });
        var cookies = new Mock<IBrowserCookieStorageService>();
        cookies.Setup(service => service.RemoveAsync(It.IsAny<string>())).Returns((string name) =>
        {
            steps.Add(name);
            return cookieFails ? Task.FromException(new InvalidOperationException()) : Task.CompletedTask;
        });
        await using var renderer = WebComponentRenderer.Create(services =>
        {
            services.AddSingleton<NavigationManager>(navigation);
            services.AddSingleton(authentication.Object);
            services.AddSingleton(coordinator.Object);
            services.AddSingleton(cookies.Object);
        });

        await renderer.RenderAsync<Logout>();

        Assert.Equal(["logout", "my-cart"], steps);
        Assert.Equal("/authentication/login/account", Assert.Single(navigation.Navigations).Uri);
    }

    private Microsoft.AspNetCore.Components.Web.HtmlRenderer CreateLoginRenderer(params string[] roles) => WebComponentRenderer.Create(services =>
    {
        services.AddSingleton<NavigationManager>(navigation);
        services.AddSingleton<AuthenticationStateProvider>(new TestAuthenticationStateProvider(WebComponentRenderer.State(roles)));
    });
}
