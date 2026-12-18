namespace BlazorShop.Tests.Presentation.Authentication;

using System.Reflection;
using BlazorShop.Web.Authentication.Components;
using BlazorShop.Web.Authentication.Providers;
using BlazorShop.Web.Shared.Models;
using BlazorShop.Web.Shared.Models.Authentication;
using BlazorShop.Web.Shared.Services.Contracts;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

public sealed class EmailChangeConfirmationRenderingTests
{
    private const string Base = "https://example.test/";
    private const string PageUri = Base + "confirm-email-change";
    private const string NewEmail = "new.user@example.test";
    private const string SuccessText = "Your sign-in email was changed.";
    private const string InvalidText = "This email change link is invalid or has expired.";

    private readonly EmailChangeConfirmationState state = new();
    private readonly Mock<IAuthenticationService> authentication = new();
    private readonly Mock<IAuthenticationStateNotifier> notifier = new();
    private readonly List<string?> confirmedAtNotification = [];

    public EmailChangeConfirmationRenderingTests()
    {
        // The re-render after the sign-out must already see the outcome.
        notifier.Setup(n => n.NotifyAuthenticationState()).Callback(() => confirmedAtNotification.Add(state.ConfirmedEmail));
    }

    [Fact]
    public async Task RenderedAgainAfterTheSignOut_ShowsTheSuccessAndPlainTextEmail_WithoutASecondPost()
    {
        Confirms(success: true);
        var navigation = new TestNavigationManager(LinkUri("valid-token"));
        await using var renderer = CreateRenderer(navigation);

        var first = await RenderAsync(renderer);
        Assert.Contains(SuccessText, first, StringComparison.Ordinal);
        Assert.Contains($"<strong class=\"break-all\">{NewEmail}</strong>", first, StringComparison.Ordinal);
        Assert.Equal(PageUri, navigation.Uri);
        Assert.Equal([NewEmail], confirmedAtNotification);

        // AuthorizeRouteView renders the page again (more than once) on the authentication change.
        for (var remount = 0; remount < 2; remount++)
        {
            var again = await RenderAsync(renderer);
            Assert.Contains(SuccessText, again, StringComparison.Ordinal);
            Assert.Contains($"<strong class=\"break-all\">{NewEmail}</strong>", again, StringComparison.Ordinal);
            Assert.DoesNotContain(InvalidText, again, StringComparison.Ordinal);
        }

        authentication.Verify(a => a.ConfirmEmailChangeAsync(It.Is<EmailChangeConfirmationModel>(m =>
            m.UserId == "user-1" && m.NewEmail == NewEmail && m.Token == "valid-token")), Times.Once);
        Assert.Equal(NewEmail, state.ConfirmedEmail);
    }

    [Fact]
    public async Task LeavingThePage_ClearsTheOutcome_SoALaterVisitWithoutALinkIsInvalid()
    {
        Confirms(success: true);
        var navigation = new TestNavigationManager(LinkUri("valid-token"));
        await using var renderer = CreateRenderer(navigation);
        Assert.Contains(SuccessText, await RenderAsync(renderer), StringComparison.Ordinal);

        navigation.NavigateTo("/authentication/login/account");
        Assert.Null(state.ConfirmedEmail);

        navigation.NavigateTo("/confirm-email-change");
        var later = await RenderAsync(renderer);
        Assert.Contains(InvalidText, later, StringComparison.Ordinal);
        Assert.DoesNotContain(SuccessText, later, StringComparison.Ordinal);
        Assert.DoesNotContain(NewEmail, later, StringComparison.Ordinal);
        authentication.Verify(a => a.ConfirmEmailChangeAsync(It.IsAny<EmailChangeConfirmationModel>()), Times.Once);
    }

    [Fact]
    public async Task ANewLinkAttempt_ClearsAnEarlierOutcome_AndAFailedConfirmationIsInvalid()
    {
        state.SetConfirmed("earlier@example.test");
        Confirms(success: false);
        var navigation = new TestNavigationManager(LinkUri("used-token"));
        await using var renderer = CreateRenderer(navigation);

        var html = await RenderAsync(renderer);

        Assert.Contains(InvalidText, html, StringComparison.Ordinal);
        Assert.DoesNotContain(SuccessText, html, StringComparison.Ordinal);
        Assert.DoesNotContain("earlier@example.test", html, StringComparison.Ordinal);
        Assert.Null(state.ConfirmedEmail);
        Assert.Equal(PageUri, navigation.Uri);
        Assert.Empty(confirmedAtNotification);
        authentication.Verify(a => a.ConfirmEmailChangeAsync(It.IsAny<EmailChangeConfirmationModel>()), Times.Once);
    }

    [Fact]
    public void GoToLogin_ClearsTheOutcome_OnBothScreens()
    {
        var markup = ReadRepositoryFile("BlazorShop.Presentation/BlazorShop.Web/Authentication/Components/EmailChangeConfirmation.razor");

        Assert.Equal(2, markup.Split("href=\"/authentication/login/account\" class=\"bs-button bs-button-primary v2-full\" @onclick=\"ConfirmationState.Clear\"").Length - 1);
        Assert.DoesNotContain("sessionStorage", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("localStorage", markup, StringComparison.Ordinal);
    }

    private static string LinkUri(string token) => $"{PageUri}#userId=user-1&email={Uri.EscapeDataString(NewEmail)}&token={token}";

    private void Confirms(bool success) => authentication
        .Setup(a => a.ConfirmEmailChangeAsync(It.IsAny<EmailChangeConfirmationModel>()))
        .ReturnsAsync(new ServiceResponse(success, success ? "Email changed." : "This email change link is invalid or has expired."));

    private static async Task<string> RenderAsync(HtmlRenderer renderer) => await renderer.Dispatcher.InvokeAsync(async () =>
        (await renderer.RenderComponentAsync<EmailChangeConfirmation>()).ToHtmlString());

    // The Web _Imports.razor injects shared services into every component; supply inert mocks.
    private HtmlRenderer CreateRenderer(NavigationManager navigation)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton(navigation);
        services.AddSingleton(state);
        services.AddSingleton(authentication.Object);
        services.AddSingleton(notifier.Object);
        var injected = typeof(EmailChangeConfirmation)
            .GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(property => property.GetCustomAttribute<InjectAttribute>() is not null)
            .Select(property => property.PropertyType)
            .Where(type => type != typeof(NavigationManager) && type != typeof(EmailChangeConfirmationState)
                && type != typeof(IAuthenticationService) && type != typeof(IAuthenticationStateNotifier))
            .Distinct();
        foreach (var type in injected)
        {
            var mock = (Mock)Activator.CreateInstance(typeof(Mock<>).MakeGenericType(type))!;
            services.AddSingleton(type, mock.Object);
        }

        var provider = services.BuildServiceProvider();
        return new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
    }

    private static string ReadRepositoryFile(string relativePath)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BlazorShop.sln")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(directory.FullName, relativePath));
    }

    private sealed class TestNavigationManager : NavigationManager
    {
        public TestNavigationManager(string uri) => Initialize(Base, uri);

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
            Uri = ToAbsoluteUri(uri).ToString();
            NotifyLocationChanged(isInterceptedLink: false);
        }
    }
}
