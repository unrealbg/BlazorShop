namespace BlazorShop.Tests.Presentation.Notifications;

using System.Text.RegularExpressions;
using BlazorShop.Tests.Presentation.Support;
using BlazorShop.Web.Components.Notifications;
using BlazorShop.Web.Shared.Services;
using BlazorShop.Web.Shared.Services.Contracts;
using BlazorShop.Web.Shared.Toast;
using Microsoft.Extensions.DependencyInjection;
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
        await using var renderer = WebComponentRenderer.Create(services => services.AddSingleton<IToastService>(toasts));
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
        Assert.Contains("<div class=\"bs-toast-stack\" aria-live=\"polite\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stack_KeepsTheThreeNewestToastsInOrder_WhateverPositionTheyAskFor()
    {
        var toasts = new ToastService();
        await using var renderer = WebComponentRenderer.Create(services => services.AddSingleton<IToastService>(toasts));
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var root = await renderer.RenderComponentAsync<Toast>();
            Assert.DoesNotContain("bs-toast-card", root.ToHtmlString(), StringComparison.Ordinal);
            var positions = new[] { ToastPosition.TopRight, ToastPosition.TopLeft, ToastPosition.BottomRight, ToastPosition.BottomLeft, ToastPosition.Top };
            for (var number = 1; number <= positions.Length; number++)
            {
                toasts.ShowToast(ToastLevel.Success, $"Message {number}", "Cart", ToastIcon.Success, positions[number - 1], persist: true);
            }

            return root.ToHtmlString();
        });

        Assert.Single(Regex.Matches(html, "bs-toast-stack"));
        Assert.Equal(3, Regex.Matches(html, "class=\"bs-toast-card Success\"").Count);
        Assert.Equal(["Message 3", "Message 4", "Message 5"], Regex.Matches(html, "Message \\d").Select(match => match.Value));
    }

    [Theory]
    [InlineData("BlazorShop.Presentation/BlazorShop.Web/Components/Notifications/Toast.razor.css", ".bs-toast-stack", ".bs-toast-card")]
    [InlineData("BlazorShop.Presentation/BlazorShop.Storefront/wwwroot/css/ui-v2-storefront.css", ".bs-v2-toast-stack", ".bs-v2-toast")]
    public void Styles_AnchorAClickThroughStackBottomRight_WithOpaqueCards(string path, string stack, string card)
    {
        var css = ReadRepositoryFile(path);
        var stackRule = Rule(css, stack);
        var cardRule = Rule(css, card);

        Assert.Equal("column", stackRule["flex-direction"]);
        Assert.Equal("none", stackRule["pointer-events"]);
        Assert.Equal("1.25rem", stackRule["right"]);
        Assert.Equal("1.25rem", stackRule["bottom"]);
        Assert.Equal("360px", stackRule["max-width"]);
        Assert.False(stackRule.ContainsKey("top"));
        Assert.Equal("auto", cardRule["pointer-events"]);
        Assert.Equal("var(--obs-surface)", cardRule["background"]);
        Assert.Equal("var(--obs-ink)", cardRule["color"]);
    }

    private static Dictionary<string, string> Rule(string css, string selector)
    {
        var body = Regex.Match(css, $"^{Regex.Escape(selector)} \\{{(?<body>[^}}]*)\\}}", RegexOptions.Multiline).Groups["body"].Value;
        return Regex.Matches(body, "(?<name>[a-z-]+): (?<value>[^;]+);")
            .ToDictionary(match => match.Groups["name"].Value, match => match.Groups["value"].Value);
    }

    [Fact]
    public void Markup_HasNoMarkupStringCast()
    {
        var markup = ReadRepositoryFile("BlazorShop.Presentation/BlazorShop.Web/Components/Notifications/Toast.razor");
        Assert.DoesNotContain("MarkupString", markup, StringComparison.Ordinal);
    }

    private static string ReadRepositoryFile(string path)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BlazorShop.sln")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(directory.FullName, path));
    }
}
