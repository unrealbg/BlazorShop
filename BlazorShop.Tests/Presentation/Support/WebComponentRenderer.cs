namespace BlazorShop.Tests.Presentation.Support;

using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Moq;

/// <summary>
/// Renders BlazorShop.Web components to HTML. Its _Imports.razor injects shared services into every
/// component, so each service a test does not supply is an inert mock.
/// </summary>
internal static class WebComponentRenderer
{
    public static HtmlRenderer Create(Action<IServiceCollection> configure)
    {
        var services = new ServiceCollection().AddLogging();
        configure(services);
        services.TryAddSingleton<NavigationManager>(new RecordingNavigationManager());
        var injected = typeof(BlazorShop.Web.App).Assembly.GetTypes()
            .Where(type => typeof(IComponent).IsAssignableFrom(type) && !type.IsAbstract)
            .SelectMany(type => type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            .Where(property => property.GetCustomAttribute<InjectAttribute>() is not null)
            .Select(property => property.PropertyType)
            .Where(type => type.IsInterface || type.IsAbstract)
            .Distinct();
        foreach (var type in injected)
        {
            services.TryAddSingleton(type, _ => ((Mock)Activator.CreateInstance(typeof(Mock<>).MakeGenericType(type))!).Object);
        }

        var provider = services.BuildServiceProvider();
        return new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
    }

    public static Task<string> RenderAsync<TComponent>(this HtmlRenderer renderer, params (string Name, object? Value)[] parameters)
        where TComponent : IComponent
        => renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<TComponent>(
            ParameterView.FromDictionary(parameters.ToDictionary(parameter => parameter.Name, parameter => parameter.Value)))).ToHtmlString());

    /// <summary>An anonymous visitor without roles; otherwise a signed-in user with exactly these roles.</summary>
    public static AuthenticationState State(params string[] roles) => new(new ClaimsPrincipal(roles.Length == 0
        ? new ClaimsIdentity()
        : new ClaimsIdentity(roles.Select(role => new Claim(ClaimTypes.Role, role)), "test")));
}

internal sealed class TestAuthenticationStateProvider(AuthenticationState state) : AuthenticationStateProvider
{
    private AuthenticationState current = state;

    public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(current);

    public void Change(AuthenticationState next)
    {
        current = next;
        NotifyAuthenticationStateChanged(Task.FromResult(next));
    }
}

internal sealed class RecordingNavigationManager : NavigationManager
{
    public RecordingNavigationManager() => Initialize("https://account.example.test/", "https://account.example.test/");

    public List<(string Uri, bool Replace)> Navigations { get; } = [];

    protected override void NavigateToCore(string uri, NavigationOptions options) => Navigations.Add((uri, options.ReplaceHistoryEntry));
}
