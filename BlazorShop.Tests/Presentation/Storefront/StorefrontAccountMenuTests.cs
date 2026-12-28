namespace BlazorShop.Tests.Presentation.Storefront;

using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

public sealed class StorefrontAccountMenuTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Account = "https://account.example.test";

    [Theory]
    [InlineData(null)]
    [InlineData("blazorshop-auth-ui=")]
    [InlineData("blazorshop-auth-ui=ADMIN")]
    [InlineData("blazorshop-auth-ui=%3Cscript%3Ealert(1)%3C/script%3E")]
    public async Task WithoutAValidHint_OffersSignInAndRegister(string? cookie)
    {
        using var response = await GetAsync("/about-us", cookie);
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal([("Sign in", "/signin"), ("Register", "/register")], MenuLinks(html));
        Assert.DoesNotContain("alert(1)", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CustomerHint_OffersAccountOrdersAndSignOut()
    {
        using var response = await GetAsync("/about-us", "blazorshop-auth-ui=user");

        Assert.Equal(
            [("My Account", $"{Account}/account"), ("My Orders", $"{Account}/account/orders"), ("Sign out", $"{Account}/authentication/logout")],
            MenuLinks(await response.Content.ReadAsStringAsync()));
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        Assert.Contains("private", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task AdminHint_OffersTheDashboardAccountAndSignOut()
    {
        using var response = await GetAsync("/about-us", "blazorshop-auth-ui=admin");

        Assert.Equal(
            [("Admin Dashboard", $"{Account}/admin"), ("My Account", $"{Account}/account"), ("Sign out", $"{Account}/authentication/logout")],
            MenuLinks(await response.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task Hint_IsNeverTreatedAsASession()
    {
        using var checkout = await GetAsync("/checkout", "blazorshop-auth-ui=admin");

        Assert.Equal($"{Account}/authentication/login/account/checkout", checkout.Headers.Location?.ToString());
    }

    private async Task<HttpResponseMessage> GetAsync(string path, string? cookie)
    {
        using var client = factory.WithWebHostBuilder(builder => builder.UseSetting("ClientApp:BaseUrl", Account))
            .CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        return await client.SendAsync(request);
    }

    private static IEnumerable<(string Text, string Href)> MenuLinks(string html) =>
        Regex.Matches(html, "<a href=\"(?<href>[^\"]+)\" class=\"bs-storefront-account-menu__link\">(?<text>[^<]+)</a>")
            .Select(match => (match.Groups["text"].Value, match.Groups["href"].Value));
}
