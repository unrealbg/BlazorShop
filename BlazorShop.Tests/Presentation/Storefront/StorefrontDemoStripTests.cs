namespace BlazorShop.Tests.Presentation.Storefront;

using Microsoft.AspNetCore.Mvc.Testing;

using Xunit;

public sealed class StorefrontDemoStripTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("another-cookie=value", false)]
    [InlineData("blazorshop-demo-session=synthetic", true)]
    public async Task DemoStrip_RendersOnlyForDemoSessions(string? cookie, bool expected)
    {
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        using var request = new HttpRequestMessage(HttpMethod.Get, "/about-us");
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        using var response = await client.SendAsync(request);
        var html = await response.Content.ReadAsStringAsync();

        response.EnsureSuccessStatusCode();
        Assert.Equal(expected, html.Contains("aria-label=\"Demo session\"", StringComparison.Ordinal));
        Assert.DoesNotContain("synthetic", html, StringComparison.Ordinal);
        if (expected)
        {
            Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        }
    }
}
