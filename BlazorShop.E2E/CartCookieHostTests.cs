namespace BlazorShop.E2E;

using System.Text.Json;
using System.Text.RegularExpressions;

using Microsoft.Playwright;
using Microsoft.Playwright.Xunit;

/// <summary>
/// Runs the shipped storefront and client app cart scripts in a real browser on two different host names.
/// Cookies ignore ports, so the Aspire localhost topology cannot detect a cart that is lost between hosts.
/// </summary>
public sealed class CartCookieHostTests : PageTest
{
    private const string CartName = "my-cart";
    private const string AuthUiHintName = "blazorshop-auth-ui";
    private const string SharedDomain = ".example.test";
    private const string ShopHost = "shop.example.test";
    private const string AccountHost = "account.example.test";
    private const string ProductId = "22222222-2222-2222-2222-222222222222";
    private const string LegacyProductId = "33333333-3333-3333-3333-333333333333";

    private int _cartPageRequests;

    [Fact]
    public async Task SharedDomain_CartFollowsTheCustomerAndIsRemovedOnBothHosts()
    {
        await ServeHostsAsync(SharedDomain);

        foreach (var shopHost in new[] { ShopHost, "example.test" })
        {
            await AddToCartAsync(shopHost);
            await AddToCartAsync(shopHost);

            var cookie = Assert.Single(await CartCookiesAsync());
            AssertCartAttributes(cookie, SharedDomain);
            var clientCart = await ReadClientCartAsync();
            Assert.Contains(ProductId, clientCart);
            Assert.Contains("\"Quantity\":2", clientCart);
            Assert.Equal(clientCart, await ReadClientBadgeAsync());

            await InvokeClientStorageAsync($"setCookie('{CartName}', '[{{\"ProductId\":\"{ProductId}\",\"Quantity\":5}}]', 30)");
            AssertCartAttributes(Assert.Single(await CartCookiesAsync()), SharedDomain);
            await Page.GotoAsync($"https://{shopHost}/");
            await Expect(Page.Locator("[data-storefront-cart-badge]")).ToHaveTextAsync("5");

            await InvokeClientStorageAsync($"removeCookie('{CartName}')");
            Assert.Empty(await CartCookiesAsync());
            await Page.GotoAsync($"https://{shopHost}/");
            await Expect(Page.Locator("[data-storefront-cart-badge]")).ToHaveTextAsync("0");

            await AddToCartAsync(shopHost);
            await Page.Locator("[data-storefront-cart-clear]").ClickAsync();
            await Expect(Page.Locator("[data-storefront-cart-badge]")).ToHaveTextAsync("0");
            Assert.Null(await ReadClientCartAsync());
            Assert.Empty(await CartCookiesAsync());
        }

        await AssertAuthUiHintAsync(SharedDomain, AccountHost);
    }

    [Fact]
    public async Task SharedDomain_LegacyHostOnlyCartIsAdoptedAndNeverShadowsTheSharedCart()
    {
        await ServeHostsAsync(SharedDomain);

        await AddHostOnlyCartAsync(ShopHost);
        await Page.GotoAsync($"https://{ShopHost}/");
        await Expect(Page.Locator("[data-storefront-cart-badge]")).ToHaveTextAsync("7");
        AssertCartAttributes(Assert.Single(await CartCookiesAsync()), SharedDomain);
        Assert.Contains(LegacyProductId, await ReadClientCartAsync());

        await Context.ClearCookiesAsync();
        await AddHostOnlyCartAsync(AccountHost);
        Assert.Contains(LegacyProductId, await ReadClientCartAsync());
        AssertCartAttributes(Assert.Single(await CartCookiesAsync()), SharedDomain);

        await Context.ClearCookiesAsync();
        await AddHostOnlyCartAsync(ShopHost);
        await AddHostOnlyCartAsync(AccountHost);
        await AddSharedCartAsync();
        Assert.Equal(3, (await CartCookiesAsync()).Count);

        Assert.Contains(ProductId, await ReadClientCartAsync());
        _cartPageRequests = 0;
        await Page.GotoAsync($"https://{ShopHost}/my-cart");
        await Page.WaitForFunctionAsync("() => performance.getEntriesByType('navigation')[0].type === 'reload'");
        await Expect(Page.Locator("[data-storefront-cart-badge]")).ToHaveTextAsync("1");
        Assert.Equal(2, _cartPageRequests);

        var shared = Assert.Single(await CartCookiesAsync());
        Assert.Equal(SharedDomain, shared.Domain);
        Assert.Contains(ProductId, Uri.UnescapeDataString(shared.Value));
    }

    [Fact]
    public async Task HostOnly_CartIsKeptWithoutASharedDomainOrOutsideIt()
    {
        foreach (var (domain, host) in new[]
        {
            (string.Empty, ShopHost),
            (SharedDomain, "localhost"),
            (SharedDomain, "shop.notexample.test"),
        })
        {
            await Context.UnrouteAllAsync();
            await Context.ClearCookiesAsync();
            await ServeHostsAsync(domain);

            await AddToCartAsync(host);
            AssertCartAttributes(Assert.Single(await CartCookiesAsync()), host);
            Assert.Contains(ProductId, await ReadClientCartAsync(host));
            Assert.Null(await ReadClientCartAsync());

            await InvokeClientStorageAsync($"setCookie('{CartName}', '[{{\"ProductId\":\"{ProductId}\",\"Quantity\":3}}]', 30)", host);
            AssertCartAttributes(Assert.Single(await CartCookiesAsync()), host);
            await InvokeClientStorageAsync("setCookie('other', '1', 30)", host);
            Assert.False(Assert.Single(await Context.CookiesAsync(), cookie => cookie.Name == "other").Secure);
            await InvokeClientStorageAsync($"removeCookie('{CartName}')", host);
            Assert.Empty(await CartCookiesAsync());
            await AssertAuthUiHintAsync(host, host);
        }
    }

    // The storefront's account menu hint follows the cart's domain rule.
    private async Task AssertAuthUiHintAsync(string domain, string host)
    {
        await InvokeClientStorageAsync($"setCookie('{AuthUiHintName}', 'user', 14)", host);
        var hint = Assert.Single(await Context.CookiesAsync(), cookie => cookie.Name == AuthUiHintName);
        Assert.Equal("user", hint.Value);
        AssertCartAttributes(hint, domain);
        await InvokeClientStorageAsync($"setCookie('{AuthUiHintName}', 'user', 30 / 1440)", host); // demo session: 30 minutes
        await AssertCookieLifetimeAsync(AuthUiHintName, 1700, 1801);
        await InvokeClientStorageAsync($"removeCookie('{AuthUiHintName}')", host);
        Assert.DoesNotContain(await Context.CookiesAsync(), cookie => cookie.Name == AuthUiHintName);
    }

    // Playwright for .NET exposes a cookie's Expires as a float, which can only hold multiples of 128 seconds
    // for current Unix times: a 1800-second lifetime reads as 1792 or, for 8 seconds of every 128, as 1920.
    // The storage state JSON carries the browser's exact value.
    private async Task AssertCookieLifetimeAsync(string name, int minSeconds, int maxSeconds)
    {
        using var state = JsonDocument.Parse(await Context.StorageStateAsync());
        var cookie = Assert.Single(state.RootElement.GetProperty("cookies").EnumerateArray(), item => item.GetProperty("name").GetString() == name);
        var expires = cookie.GetProperty("expires").GetDouble();
        var testClock = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var browserClock = await Page.EvaluateAsync<double>("() => Date.now() / 1000");
        var lifetime = expires - testClock;
        Assert.True(
            lifetime >= minSeconds && lifetime <= maxSeconds,
            FormattableString.Invariant($"Cookie '{name}' lifetime {lifetime:F3} s is outside {minSeconds}-{maxSeconds} s: raw expires={expires:F3}, test clock={testClock}, browser clock={browserClock:F3}."));
    }

    private async Task ServeHostsAsync(string cartDomain)
    {
        var webRoot = Path.Combine(RepositoryRoot(), "BlazorShop.Presentation", "BlazorShop.Web");
        var storefrontScript = await File.ReadAllTextAsync(Path.Combine(
            RepositoryRoot(), "BlazorShop.Presentation", "BlazorShop.Storefront", "wwwroot", "js", "storefrontCommerce.js"));

        // Uses the module body that the production nginx template returns, not a copy of it.
        var nginx = await File.ReadAllTextAsync(Path.Combine(webRoot, "nginx.conf"));
        var clientConfig = Regex.Match(nginx, @"location = /js/cartCookieConfig\.js \{[^}]*?return 200 '(?<body>[^\r\n]*)';").Groups["body"].Value
            .Replace("${BLAZORSHOP_CART_COOKIE_DOMAIN}", cartDomain, StringComparison.Ordinal);
        Assert.Equal($"export const cartCookieDomain = \"{cartDomain}\";", clientConfig);

        await Context.RouteAsync("**/*", async route =>
        {
            var path = new Uri(route.Request.Url).AbsolutePath;
            if (path == "/my-cart")
            {
                Interlocked.Increment(ref _cartPageRequests);
            }

            await route.FulfillAsync(path switch
            {
                "/js/storefrontCommerce.js" => new() { ContentType = "text/javascript", Body = storefrontScript },
                "/js/cartCookieConfig.js" => new() { ContentType = "text/javascript", Body = clientConfig },
                "/js/cookieStorage.js" or "/js/cartBadge.js" => new()
                {
                    ContentType = "text/javascript",
                    Body = await File.ReadAllTextAsync(Path.Combine(webRoot, "wwwroot", path.TrimStart('/'))),
                },
                "/client" => new() { ContentType = "text/html", Body = "<!doctype html><title>Client</title>" },
                "/" or "/my-cart" => new()
                {
                    ContentType = "text/html",
                    Body = $"""
                        <!doctype html><title>Shop</title>
                        <div {(path == "/my-cart" ? "data-storefront-cart-page" : string.Empty)}>
                          <span data-storefront-cart-badge></span>
                          <button data-storefront-add-to-cart data-product-id="{ProductId}" data-product-name="Runner" data-unit-price="10">Add</button>
                          <button data-storefront-cart-clear>Clear</button>
                        </div>
                        <script src="/js/storefrontCommerce.js" data-cart-cookie-domain="{cartDomain}"></script>
                        """,
                },
                _ => new() { Status = 404 },
            });
        });
    }

    private async Task AddToCartAsync(string host)
    {
        await Page.GotoAsync($"{Origin(host)}/");
        await Page.Locator("[data-storefront-add-to-cart]").ClickAsync();
    }

    private Task<string?> ReadClientCartAsync(string host = AccountHost)
        => InvokeClientStorageAsync($"getCookie('{CartName}')", host);

    private async Task<string?> InvokeClientStorageAsync(string call, string host = AccountHost)
    {
        await Page.GotoAsync($"{Origin(host)}/client");
        return await Page.EvaluateAsync<string?>($"async () => (await import('/js/cookieStorage.js')).{call} ?? null");
    }

    private async Task<string?> ReadClientBadgeAsync()
    {
        await Page.GotoAsync($"https://{AccountHost}/client");
        return await Page.EvaluateAsync<string?>("async () => (await import('/js/cartBadge.js')).getCartCookie()");
    }

    // Same statement as the previous release: no Domain, SameSite or Secure. Playwright would add Secure for an https URL.
    private async Task AddHostOnlyCartAsync(string host)
    {
        await Page.GotoAsync($"https://{host}/client");
        await Page.EvaluateAsync(
            "value => { document.cookie = `my-cart=${value}; expires=${new Date(Date.now() + 864e5).toUTCString()}; path=/`; }",
            CartValue(LegacyProductId, 7));
        Assert.False(Assert.Single(await CartCookiesAsync(), cookie => cookie.Domain == host).Secure);
    }

    private Task AddSharedCartAsync()
        => Context.AddCookiesAsync([new Cookie { Name = CartName, Domain = SharedDomain, Path = "/", Value = CartValue(ProductId, 1) }]);

    private void AssertCartAttributes(BrowserContextCookiesResult cookie, string domain)
    {
        Assert.Equal(domain, cookie.Domain);
        Assert.Equal("/", cookie.Path);
        Assert.Equal(domain != "localhost", cookie.Secure);

        // Playwright's WebKit on Windows reports None for every cookie, including explicit Lax and Strict ones.
        if (!(BrowserName == "webkit" && OperatingSystem.IsWindows()))
        {
            Assert.Equal(SameSiteAttribute.Lax, cookie.SameSite);
        }
    }

    // localhost runs over plain HTTP to prove that the cart does not depend on Secure cookies.
    private static string Origin(string host) => host == "localhost" ? "http://localhost" : $"https://{host}";

    private static string CartValue(string productId, int quantity)
        => Uri.EscapeDataString($"[{{\"ProductId\":\"{productId}\",\"Quantity\":{quantity}}}]");

    private async Task<IReadOnlyList<BrowserContextCookiesResult>> CartCookiesAsync()
        => (await Context.CookiesAsync()).Where(cookie => cookie.Name == CartName).ToArray();

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BlazorShop.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Unable to locate BlazorShop.sln.");
    }
}
