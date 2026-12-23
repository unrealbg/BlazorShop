namespace BlazorShop.Tests.Presentation.Notifications;

using System.Reflection;
using BlazorShop.Web.Components.Notifications;
using BlazorShop.Web.Shared.Services;
using BlazorShop.Web.Shared.Services.Contracts;
using BlazorShop.Web.Shared.Toast;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

public sealed class ToastRenderingTests
{
    private const string Payload = "<script>alert('x')</script>";

    [Theory]
    [InlineData(ToastPosition.TopRight)]
    [InlineData(ToastPosition.TopLeft)]
    [InlineData(ToastPosition.BottomRight)]
    [InlineData(ToastPosition.BottomLeft)]
    public async Task Message_IsRenderedAsEscapedPlainText_InEveryPosition(ToastPosition position)
    {
        var toasts = new ToastService();
        await using var renderer = CreateRenderer(toasts);
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var root = await renderer.RenderComponentAsync<Toast>();
            toasts.ShowToast(ToastLevel.Error, Payload, "Heading <b>bold</b>", ToastIcon.Error, position, persist: true);
            return root.ToHtmlString();
        });

        Assert.Contains("&lt;script&gt;alert(&#x27;x&#x27;)&lt;/script&gt;", html, StringComparison.Ordinal);
        Assert.Contains("Heading &lt;b&gt;bold&lt;/b&gt;", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<b>bold</b>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Markup_HasNoMarkupStringCast()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BlazorShop.sln")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        var markup = File.ReadAllText(Path.Combine(directory.FullName, "BlazorShop.Presentation/BlazorShop.Web/Components/Notifications/Toast.razor"));
        Assert.DoesNotContain("MarkupString", markup, StringComparison.Ordinal);
    }

    // The Web _Imports.razor injects shared services into every component; supply inert mocks.
    private static HtmlRenderer CreateRenderer(IToastService toasts)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton(toasts);
        var injected = typeof(Toast)
            .GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(property => property.GetCustomAttribute<InjectAttribute>() is not null)
            .Select(property => property.PropertyType)
            .Where(type => type != typeof(IToastService))
            .Distinct();
        foreach (var type in injected)
        {
            if (type.IsAbstract || type.IsInterface)
            {
                var mock = (Mock)Activator.CreateInstance(typeof(Mock<>).MakeGenericType(type))!;
                services.AddSingleton(type, mock.Object);
            }
        }

        services.AddSingleton<NavigationManager>(new TestNavigationManager());
        var provider = services.BuildServiceProvider();
        return new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
    }

    private sealed class TestNavigationManager : NavigationManager
    {
        public TestNavigationManager() => Initialize("https://example.test/", "https://example.test/");
    }
}
