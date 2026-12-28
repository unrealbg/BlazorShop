namespace BlazorShop.Tests.Presentation.Payments;

using System.Text.RegularExpressions;
using BlazorShop.Domain.Contracts.Payment;
using BlazorShop.Tests.Presentation.Support;
using BlazorShop.Web.Pages.Payments;
using BlazorShop.Web.Services;
using BlazorShop.Web.Services.Contracts;
using BlazorShop.Web.Shared.CookieStorage.Contracts;
using BlazorShop.Web.Shared.Models;
using BlazorShop.Web.Shared.Models.Payment;
using BlazorShop.Web.Shared.Models.Product;
using BlazorShop.Web.Shared.Services.Contracts;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

public sealed class CheckoutAdminNoticeTests
{
    private const string Notice = "Admin accounts cannot place customer orders. Sign in with a customer account to complete checkout. Signing out empties the cart.";

    [Theory]
    [InlineData(true, "Admin")]
    [InlineData(false, "User")]
    [InlineData(false, "Admin", "User")]
    public async Task Checkout_BlocksOnlyAdminsWithoutTheCustomerRole(bool blocked, params string[] roles)
    {
        var product = Guid.NewGuid();
        var cookies = new Mock<IBrowserCookieStorageService>();
        cookies.Setup(service => service.GetAsync("my-cart")).ReturnsAsync($"[{{\"ProductId\":\"{product}\",\"Quantity\":1}}]");
        var products = new Mock<IProductService>();
        products.Setup(service => service.GetByIdAsync(product)).ReturnsAsync(
            QueryResult<GetProduct>.Succeeded(new GetProduct { Id = product, Name = "Runner", Price = 10m, Quantity = 5 }));
        var methods = new Mock<IPaymentMethodService>();
        methods.Setup(service => service.GetPaymentMethods()).ReturnsAsync(QueryResult<IEnumerable<GetPaymentMethod>>.Succeeded([]));
        var checkout = new Mock<ICartService>();
        checkout.Setup(service => service.GetShippingPolicyAsync()).ReturnsAsync(QueryResult<ShippingPolicy>.Succeeded(new ShippingPolicy(4.99m, 100m, "EUR")));
        await using var renderer = WebComponentRenderer.Create(services =>
        {
            services.AddAuthorizationCore();
            services.AddCascadingAuthenticationState();
            services.AddSingleton<AuthenticationStateProvider>(new TestAuthenticationStateProvider(WebComponentRenderer.State(roles)));
            services.AddSingleton(cookies.Object);
            services.AddSingleton(products.Object);
            services.AddSingleton(methods.Object);
            services.AddSingleton(checkout.Object);
            services.AddSingleton<IQueryFailureNotifier>(new QueryFailureNotifier(Mock.Of<INotificationService>()));
        });

        var html = await renderer.RenderAsync<Cart>();

        var submit = Assert.Single(Regex.Matches(html, "<button[^>]*>Checkout</button>")).Value;
        Assert.Equal(blocked, submit.Contains(" disabled", StringComparison.Ordinal));
        Assert.Equal(blocked, Regex.IsMatch(html, $"role=\"alert\" class=\"v2-checkout-notice v2-checkout-warning\"[^>]*>{Regex.Escape(Notice)}<"));
        Assert.Contains("Runner", html, StringComparison.Ordinal);
    }
}
