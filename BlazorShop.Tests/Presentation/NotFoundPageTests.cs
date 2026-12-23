namespace BlazorShop.Tests.Presentation;

using System.Reflection;
using System.Security.Claims;

using BlazorShop.Web.Components.Notifications;
using BlazorShop.Web.Layout;
using BlazorShop.Web.Pages.Errors;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

using Moq;

using Xunit;

public sealed class NotFoundPageTests
{
    private const string Web = "BlazorShop.Presentation/BlazorShop.Web/";

    [Fact]
    public async Task Page_RendersTheObsidianCardInsideTheAccessShell()
    {
        var html = await RenderAsync(new ClaimsIdentity());

        Assert.Contains("class=\"v2-workspace v2-access\"", html);
        Assert.Contains("<main id=\"access-content\" class=\"v2-access-main\"", html);
        Assert.Contains("<section class=\"v2-auth-card v2-confirmation\" aria-labelledby=\"not-found-title\">", html);
        Assert.Contains("<h1 id=\"not-found-title\">Page not found</h1>", html);
        Assert.Contains("<a href=\"/\" class=\"bs-button bs-button-primary v2-full\">Go to Homepage</a>", html);
        Assert.Contains("Back to store", html);
        Assert.DoesNotContain("btn-primary", html);
        Assert.DoesNotContain("bs-product-shell", html);
        Assert.DoesNotContain("aria-label=\"Demo session\"", html);
    }

    [Theory]
    [InlineData(false, "/authentication/login/account", "/account")]
    [InlineData(true, "/account", "/authentication/login/account")]
    public async Task Page_LinksToSignInOrTheAccount(bool signedIn, string expected, string unexpected)
    {
        var html = await RenderAsync(signedIn ? new ClaimsIdentity("jwtAuth") : new ClaimsIdentity());

        Assert.Contains($"href=\"{expected}\"", html);
        Assert.DoesNotContain($"href=\"{unexpected}\"", html);
    }

    [Fact]
    public async Task Page_ShowsTheDemoStripForADemoToken()
    {
        var html = await RenderAsync(new ClaimsIdentity([new Claim(WorkspaceDemoStrip.DemoClaimType, "synthetic-session")], "jwtAuth"));

        Assert.Contains("aria-label=\"Demo session\"", html);
        Assert.Contains("<h1 id=\"not-found-title\">", html);
        Assert.DoesNotContain("synthetic-session", html);
    }

    [Fact]
    public void Router_UsesTheAccessLayoutForUnknownRoutes()
    {
        var app = Read("App.razor");
        var notFound = app[app.IndexOf("<NotFound>", StringComparison.Ordinal)..];

        Assert.Contains("<LayoutView Layout=\"@typeof(AccessLayout)\">", notFound);
        Assert.DoesNotContain("MainLayout", notFound);
    }

    [Fact]
    public void Page_HasNoRawMarkupInlineStylesOrScopedLegacyStyles()
    {
        var page = Read("Pages/Errors/NotFound.razor");

        Assert.DoesNotContain("MarkupString", page);
        Assert.DoesNotContain("style=", page);
        Assert.DoesNotContain("<script", page);
        Assert.False(File.Exists(Path.Combine(Root(), Web, "Pages/Errors/NotFound.razor.css")));
    }

    private static async Task<string> RenderAsync(ClaimsIdentity identity)
    {
        var state = Task.FromResult(new AuthenticationState(new ClaimsPrincipal(identity)));
        await using var services = CreateServices(typeof(AccessLayout), typeof(Toast), typeof(WorkspaceDemoStrip), typeof(NotFound));
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());

        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<CascadingValue<Task<AuthenticationState>>>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                ["Value"] = state,
                ["ChildContent"] = (RenderFragment)(builder =>
                {
                    builder.OpenComponent<LayoutView>(0);
                    builder.AddComponentParameter(1, nameof(LayoutView.Layout), typeof(AccessLayout));
                    builder.AddComponentParameter(2, nameof(LayoutView.ChildContent), (RenderFragment)(content =>
                    {
                        content.OpenComponent<NotFound>(0);
                        content.CloseComponent();
                    }));
                    builder.CloseComponent();
                }),
            }))).ToHtmlString());
    }

    // _Imports.razor injects shared services into every component; only navigation and authorization need real ones.
    private static ServiceProvider CreateServices(params Type[] components)
    {
        var services = new ServiceCollection().AddLogging().AddAuthorizationCore();
        services.AddSingleton<NavigationManager, TestNavigationManager>();
        foreach (var type in components
            .SelectMany(component => component.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            .Where(property => property.GetCustomAttribute<InjectAttribute>() is not null)
            .Select(property => property.PropertyType)
            .Distinct())
        {
            var mock = (Mock)Activator.CreateInstance(typeof(Mock<>).MakeGenericType(type))!;
            services.TryAdd(ServiceDescriptor.Singleton(type, mock.Object));
        }

        return services.BuildServiceProvider();
    }

    private static string Read(string path) => File.ReadAllText(Path.Combine(Root(), Web, path));

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BlazorShop.sln")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return directory.FullName;
    }

    private sealed class TestNavigationManager : NavigationManager
    {
        public TestNavigationManager() => Initialize("https://localhost/", "https://localhost/missing-page");
    }
}
