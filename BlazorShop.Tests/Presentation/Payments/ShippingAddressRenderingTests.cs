namespace BlazorShop.Tests.Presentation.Payments;

using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using BlazorShop.Domain.Contracts.Authentication;
using BlazorShop.Domain.Contracts.Payment;
using BlazorShop.Testing;
using BlazorShop.Tests.Presentation.Support;
using BlazorShop.Web.Components.Orders;
using BlazorShop.Web.Pages.Account;
using BlazorShop.Web.Pages.Payments;
using BlazorShop.Web.Services;
using BlazorShop.Web.Services.Contracts;
using BlazorShop.Web.Shared.CookieStorage.Contracts;
using BlazorShop.Web.Shared.Helper;
using BlazorShop.Web.Shared.Helper.Contracts;
using BlazorShop.Web.Shared.Models;
using BlazorShop.Web.Shared.Models.Admin.Orders;
using BlazorShop.Web.Shared.Models.Authentication;
using BlazorShop.Web.Shared.Models.Payment;
using BlazorShop.Web.Shared.Models.Product;
using BlazorShop.Web.Shared.Services.Contracts;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

public sealed class ShippingAddressRenderingTests
{
    private const string Fallback = "No shipping address recorded";

    private static readonly UserProfileModel Profile = new()
    {
        FullName = "Saved Customer",
        Email = "saved@example.test",
        PhoneNumber = "+359 2 000 0000",
        DefaultShippingAddress = new DefaultShippingAddress { AddressLine1 = "10 Test Street", City = "Sofia", PostalCode = "1000", Country = "Bulgaria" },
    };

    [Fact]
    public async Task Checkout_PrefillsTheFormFromTheProfile_WithLabelledFields()
    {
        var html = await RenderCheckoutAsync(QueryResult<UserProfileModel>.Succeeded(Profile));

        Assert.Equal("Saved Customer", InputValue(html, "ship-name"));
        Assert.Equal("+359 2 000 0000", InputValue(html, "ship-phone"));
        Assert.Equal("10 Test Street", InputValue(html, "ship-line1"));
        Assert.Equal(string.Empty, InputValue(html, "ship-line2"));
        Assert.Equal("Sofia", InputValue(html, "ship-city"));
        Assert.Equal("1000", InputValue(html, "ship-postal"));
        Assert.Equal("Bulgaria", InputValue(html, "ship-country"));
        foreach (var id in new[] { "ship-name", "ship-phone", "ship-line1", "ship-line2", "ship-city", "ship-postal", "ship-country", "ship-notes" })
        {
            Assert.Contains($"<label for=\"{id}\">", html, StringComparison.Ordinal);
            Assert.Contains($"data-testid=\"{id}\"", html, StringComparison.Ordinal);
        }

        // The checkout button submits this form, so it cannot skip the address.
        Assert.Matches("<form[^>]*id=\"shipping-address-form\"", html);
        Assert.Matches("<button type=\"submit\" form=\"shipping-address-form\"[^>]*>Checkout</button>", html);
        Assert.True(html.IndexOf("shipping-address-form", StringComparison.Ordinal) < html.IndexOf(">Checkout</button>", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Checkout_WithoutAProfile_StillOffersAnEmptyForm(bool throws)
    {
        var html = await RenderCheckoutAsync(throws ? null : QueryResult<UserProfileModel>.Failed("Unavailable"), throws);

        Assert.Equal(string.Empty, InputValue(html, "ship-name"));
        Assert.Equal(string.Empty, InputValue(html, "ship-line1"));
        Assert.Contains("Runner", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("80", "4.99", "100", "€ 4.99", "€ 84.99", "Add € 20.00 more for free shipping.")]
    [InlineData("99.99", "4.99", "100", "€ 4.99", "€ 104.98", "Add € 0.01 more for free shipping.")]
    [InlineData("100", "4.99", "100", "Free", "€ 100.00", "You qualify for free shipping!")]
    [InlineData("500", "4.99", null, "€ 4.99", "€ 504.99", "")]
    [InlineData("10", "0", "100", "Free", "€ 10.00", "")] // nothing to earn when shipping is always free
    public async Task Checkout_ShowsSubtotalShippingTotal_AndTheFreeShippingNotice(
        string price, string fee, string? threshold, string shipping, string total, string hint)
    {
        var policy = new ShippingPolicy(Number(fee), threshold is null ? null : Number(threshold), "EUR");

        var html = await RenderCheckoutAsync(QueryResult<UserProfileModel>.Succeeded(Profile), price: Number(price), policy: QueryResult<ShippingPolicy>.Succeeded(policy));

        Assert.Equal($"€ {Number(price):F2}", Text(html, "checkout-subtotal", "dd"));
        Assert.Equal(shipping, Text(html, "checkout-shipping", "dd"));
        Assert.Equal(shipping == "Free", html.Contains("v2-free-badge", StringComparison.Ordinal));
        Assert.Equal(total, Text(html, "checkout-total", "dd"));
        Assert.Equal(hint, Text(html, "free-shipping-hint", "p"));
        Assert.DoesNotMatch("<button type=\"submit\"[^>]* disabled[^>]*>Checkout</button>", html);
    }

    [Fact]
    public async Task Checkout_WithoutAShippingCost_ShowsNoTotalAndCannotContinue()
    {
        var html = await RenderCheckoutAsync(QueryResult<UserProfileModel>.Succeeded(Profile), policy: QueryResult<ShippingPolicy>.Failed("Unavailable"));

        Assert.Equal("Unavailable", Text(html, "checkout-shipping", "dd"));
        Assert.Equal("Unavailable", Text(html, "checkout-total", "dd"));
        Assert.Contains("Retry shipping cost", html, StringComparison.Ordinal);
        Assert.Matches("<button type=\"submit\"[^>]* disabled[^>]*>Checkout</button>", html);
    }

    [Theory]
    [InlineData("4.99", "0", "0", "Subtotal EUR 20.00 Shipping EUR 4.99 Total EUR 24.99")]
    [InlineData("0", "0", "0", "Subtotal EUR 20.00 Shipping Free Total EUR 20.00")]
    [InlineData("4.99", "3", "2", "Subtotal EUR 20.00 Discount -EUR 3.00 Shipping EUR 4.99 Tax EUR 2.00 Total EUR 23.99")]
    public async Task OrderDetails_BreakTheTotalDown(string shipping, string discount, string tax, string expected)
    {
        var order = Order(null);
        order.SubtotalAmount = 20m;
        order.ShippingAmount = Number(shipping);
        order.DiscountAmount = Number(discount);
        order.TaxAmount = Number(tax);
        order.TotalAmount = 20m - order.DiscountAmount + order.ShippingAmount + order.TaxAmount;
        await using var renderer = CustomerOrdersRenderer(order);

        var html = await renderer.RenderAsync<Orders>((nameof(Orders.Id), order.Id));

        Assert.Equal(expected, Text(html, "order-totals", "dl"));
    }

    [Fact]
    public async Task AddressForm_InvalidSubmitShowsFieldMessages_AndACorrectedOneClearsThemAndContinues()
    {
        var address = new ShippingAddressModel { City = "   " };
        var submitted = 0;
        await using var renderer = WebComponentRenderer.Create(_ => { });
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            ShippingAddressForm? form = null;
            RenderFragment content = builder =>
            {
                builder.OpenComponent<ShippingAddressForm>(0);
                builder.AddAttribute(1, nameof(ShippingAddressForm.Address), address);
                builder.AddAttribute(2, nameof(ShippingAddressForm.OnValidSubmit), EventCallback.Factory.Create(this, () => { submitted++; }));
                builder.AddComponentReferenceCapture(3, reference => form = (ShippingAddressForm)reference);
                builder.CloseComponent();
            };
            var root = await renderer.RenderComponentAsync<Host>(ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(Host.Content)] = content }));
            Assert.DoesNotContain("validation-message", root.ToHtmlString(), StringComparison.Ordinal);

            // The static renderer has no browser to focus the first invalid field in; the E2E test covers that.
            await Assert.ThrowsAsync<InvalidOperationException>(() => SubmitAsync(form!));
            Refresh(form!);
            var invalid = root.ToHtmlString();
            foreach (var message in new[] { "Recipient name", "Phone", "Address line 1", "City", "Postal code", "Country" })
            {
                Assert.Contains($"{message} is required.", invalid, StringComparison.Ordinal);
            }

            Assert.Contains("data-testid=\"shipping-address-error\"", invalid, StringComparison.Ordinal);
            Assert.Equal(0, submitted);

            address.PrefillFrom(Profile);
            address.City = "Plovdiv";
            address.AddressLine1 = "1 Test Street";
            address.PostalCode = "4000";
            address.Country = "Bulgaria";
            await SubmitAsync(form!);
            Refresh(form!);
            var valid = root.ToHtmlString();
            Assert.DoesNotContain("is required.", valid, StringComparison.Ordinal);
            Assert.DoesNotContain("shipping-address-error", valid, StringComparison.Ordinal);
            Assert.Equal(1, submitted);
        });
    }

    [Fact]
    public void Prefill_KeepsWhatWasTyped_AndNeverMixesTwoAddresses()
    {
        var typed = new ShippingAddressModel { RecipientName = "Someone Else", City = "Plovdiv" };

        typed.PrefillFrom(Profile);

        Assert.Equal("Someone Else", typed.RecipientName);
        Assert.Equal(Profile.PhoneNumber, typed.Phone);
        Assert.Equal("Plovdiv", typed.City);
        Assert.Null(typed.AddressLine1);
    }

    [Fact]
    public void AddressModel_LimitsLengths_AndSendsTrimmedValues()
    {
        var model = new ShippingAddressModel();
        model.PrefillFrom(Profile);
        model.AddressLine2 = " ";
        model.City = "  Sofia ";
        Assert.Equal((null, "Sofia"), (model.ToDto().AddressLine2, model.ToDto().City));

        model.Notes = new string('n', 501);
        var errors = new List<ValidationResult>();
        Assert.False(Validator.TryValidateObject(model, new ValidationContext(model), errors, validateAllProperties: true));
        Assert.Equal("Delivery notes must be 500 characters or fewer.", Assert.Single(errors).ErrorMessage);
    }

    [Fact]
    public async Task Profile_LoadsTheSavedPhoneAndAddressIntoTheForm()
    {
        var html = await RenderProfileAsync(QueryResult<UserProfileModel>.Succeeded(Profile));

        Assert.Contains("Default Shipping Address", html, StringComparison.Ordinal);
        Assert.Equal("+359 2 000 0000", InputValue(html, "profile-phone"));
        Assert.Equal("10 Test Street", InputValue(html, "profile-line1"));
        Assert.Equal(string.Empty, InputValue(html, "profile-line2"));
        Assert.Equal("Sofia", InputValue(html, "profile-city"));
        Assert.Equal("1000", InputValue(html, "profile-postal"));
        Assert.Equal("Bulgaria", InputValue(html, "profile-country"));
        foreach (var id in new[] { "profile-line1", "profile-line2", "profile-city", "profile-postal", "profile-country" })
        {
            Assert.Contains($"<label for=\"{id}\">", html, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Profile_ThatCannotBeLoaded_OffersRetryInsteadOfAFormThatWouldWipeSavedValues()
    {
        var html = await RenderProfileAsync(QueryResult<UserProfileModel>.Failed("Unavailable"));

        Assert.Contains(">Retry</button>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Save changes", html, StringComparison.Ordinal);
    }

    [Fact]
    public void UpdateProfilePayload_SendsOneNestedAddress_AndTreatsAClearedPhoneAsNone()
    {
        var model = UpdateProfileModel.From(Profile);
        model.PhoneNumber = string.Empty;
        model.ShippingCity = " Plovdiv ";

        Assert.True(Validator.TryValidateObject(model, new ValidationContext(model), null, validateAllProperties: true));
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(model, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        Assert.Equal(["defaultShippingAddress", "email", "fullName", "phoneNumber"], json.RootElement.EnumerateObject().Select(property => property.Name).Order());
        Assert.Equal("Plovdiv", json.RootElement.GetProperty("defaultShippingAddress").GetProperty("city").GetString());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("phoneNumber").ValueKind);
    }

    [Fact]
    public async Task CustomerOrders_ShowTheSnapshotAsText_AndTheFallbackForLegacyOrders()
    {
        var current = Order(TestShippingAddress.Create() with { RecipientName = "<script>alert(1)</script>", Notes = "<img src=x onerror=alert(1)>" });
        var legacy = Order(null);
        await using var renderer = CustomerOrdersRenderer(current, legacy);

        var list = await renderer.RenderAsync<Orders>();
        Assert.Contains("Ships to:", list, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(list, Fallback));

        var detail = await renderer.RenderAsync<Orders>((nameof(Orders.Id), current.Id));
        AssertFullAddress(detail);

        var legacyDetail = await renderer.RenderAsync<Orders>((nameof(Orders.Id), legacy.Id));
        Assert.Contains(Fallback, legacyDetail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AdminOrders_ShowTheSnapshotInTheListAndDetails_AndTheFallbackForLegacyOrders()
    {
        var current = Order(TestShippingAddress.Create() with { RecipientName = "<script>alert(1)</script>", Notes = "<img src=x onerror=alert(1)>" });
        var legacy = Order(null);
        var service = new Mock<IAdminOrderService>();
        service.Setup(orders => orders.GetAsync(It.IsAny<AdminOrderQuery>()))
            .ReturnsAsync(QueryResult<PagedResult<GetOrder>>.Succeeded(new PagedResult<GetOrder> { Items = [current, legacy] }));
        await using var renderer = WebComponentRenderer.Create(services =>
        {
            services.AddSingleton(service.Object);
            services.AddSingleton<IQueryFailureNotifier>(new QueryFailureNotifier(Mock.Of<INotificationService>()));
        });
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            BlazorShop.Web.Pages.Admin.Orders? page = null;
            RenderFragment content = builder =>
            {
                builder.OpenComponent<BlazorShop.Web.Pages.Admin.Orders>(0);
                builder.AddComponentReferenceCapture(1, reference => page = (BlazorShop.Web.Pages.Admin.Orders)reference);
                builder.CloseComponent();
            };
            var root = await renderer.RenderComponentAsync<Host>(ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(Host.Content)] = content }));

            Invoke(page!, "ToggleAll");
            Refresh(page!);
            var list = root.ToHtmlString();
            Assert.Contains("Ships to:", list, StringComparison.Ordinal);
            Assert.Single(Regex.Matches(list, Fallback));

            Invoke(page!, "ToggleAll");
            Invoke(page!, "OpenDetailsDialog", current);
            Refresh(page!);
            AssertFullAddress(root.ToHtmlString());

            Invoke(page!, "OpenDetailsDialog", legacy);
            Refresh(page!);
            Assert.Contains(Fallback, root.ToHtmlString(), StringComparison.Ordinal);
        });
    }

    private static void AssertFullAddress(string html)
    {
        foreach (var text in new[] { "10 Test Street", "Floor 2", "1000 Sofia", "Bulgaria" })
        {
            Assert.Contains($"<div>{text}</div>", html, StringComparison.Ordinal);
        }

        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", html, StringComparison.Ordinal);
        Assert.Contains("&lt;img src=x onerror=alert(1)&gt;", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<img src=x", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Fallback, html, StringComparison.Ordinal);
    }

    private static decimal Number(string value) => decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture);

    private static string Text(string html, string testId, string tag)
    {
        var element = Assert.Single(Regex.Matches(html, $"<{tag}[^>]* data-testid=\"{testId}\"[^>]*>(.*?)</{tag}>", RegexOptions.Singleline));
        var text = System.Net.WebUtility.HtmlDecode(Regex.Replace(element.Groups[1].Value, "<(/?)(span|text)[^>]*>|<[^>]+>", match => match.Groups[2].Success ? "" : " "));
        return Regex.Replace(text, "\\s+", " ").Trim();
    }

    private static string InputValue(string html, string id)
    {
        var input = Assert.Single(Regex.Matches(html, $"<input[^>]* id=\"{id}\"[^>]*>|<input id=\"{id}\"[^>]*>")).Value;
        return System.Net.WebUtility.HtmlDecode(Regex.Match(input, " value=\"([^\"]*)\"").Groups[1].Value);
    }

    private static Task SubmitAsync(ShippingAddressForm form) =>
        (Task)typeof(ShippingAddressForm).GetMethod("SubmitAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, null)!;

    private static void Invoke(object target, string method, params object?[] arguments) =>
        target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, arguments);

    private static void Refresh(ComponentBase component) =>
        typeof(ComponentBase).GetMethod("StateHasChanged", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(component, null);

    private static GetOrder Order(ShippingAddressDto? address) => new()
    {
        Id = Guid.NewGuid(),
        UserId = "user-1",
        CustomerName = "Customer",
        Reference = "COD-TEST",
        Currency = "EUR",
        ShippingAddressDetails = address,
        Lines = [],
    };

    private static HtmlRenderer CustomerOrdersRenderer(params GetOrder[] orders)
    {
        var helper = new Mock<IApiCallHelper>();
        helper.Setup(api => api.GetQueryResult<IEnumerable<GetOrder>>(It.IsAny<HttpResponseMessage>(), It.IsAny<string>()))
            .ReturnsAsync(QueryResult<IEnumerable<GetOrder>>.Succeeded(orders));
        return WebComponentRenderer.Create(services =>
        {
            services.AddSingleton(helper.Object);
            services.AddSingleton<IQueryFailureNotifier>(new QueryFailureNotifier(Mock.Of<INotificationService>()));
        });
    }

    private static async Task<string> RenderProfileAsync(QueryResult<UserProfileModel> profile)
    {
        var authentication = new Mock<IAuthenticationService>();
        authentication.Setup(service => service.GetProfile()).ReturnsAsync(profile);
        await using var renderer = WebComponentRenderer.Create(services =>
        {
            services.AddAuthorizationCore();
            services.AddCascadingAuthenticationState();
            services.AddSingleton<AuthenticationStateProvider>(new TestAuthenticationStateProvider(WebComponentRenderer.State("User")));
            services.AddSingleton(authentication.Object);
            services.AddSingleton<IQueryFailureNotifier>(new QueryFailureNotifier(Mock.Of<INotificationService>()));
        });
        return await renderer.RenderAsync<Profile>();
    }

    private static async Task<string> RenderCheckoutAsync(
        QueryResult<UserProfileModel>? profile, bool throws = false, decimal price = 10m, QueryResult<ShippingPolicy>? policy = null)
    {
        var product = Guid.NewGuid();
        var cookies = new Mock<IBrowserCookieStorageService>();
        cookies.Setup(service => service.GetAsync("my-cart")).ReturnsAsync($"[{{\"ProductId\":\"{product}\",\"Quantity\":1}}]");
        var products = new Mock<IProductService>();
        products.Setup(service => service.GetByIdAsync(product)).ReturnsAsync(
            QueryResult<GetProduct>.Succeeded(new GetProduct { Id = product, Name = "Runner", Price = price, Quantity = 5 }));
        var methods = new Mock<IPaymentMethodService>();
        methods.Setup(service => service.GetPaymentMethods()).ReturnsAsync(QueryResult<IEnumerable<GetPaymentMethod>>.Succeeded([]));
        var checkout = new Mock<ICartService>();
        checkout.Setup(service => service.GetShippingPolicyAsync())
            .ReturnsAsync(policy ?? QueryResult<ShippingPolicy>.Succeeded(new ShippingPolicy(4.99m, 100m, "EUR")));
        var authentication = new Mock<IAuthenticationService>();
        var setup = authentication.Setup(service => service.GetProfile());
        if (throws)
        {
            setup.ThrowsAsync(new HttpRequestException("Synthetic outage."));
        }
        else
        {
            setup.ReturnsAsync(profile!);
        }

        await using var renderer = WebComponentRenderer.Create(services =>
        {
            services.AddAuthorizationCore();
            services.AddCascadingAuthenticationState();
            services.AddSingleton<AuthenticationStateProvider>(new TestAuthenticationStateProvider(WebComponentRenderer.State("User")));
            services.AddSingleton(cookies.Object);
            services.AddSingleton(products.Object);
            services.AddSingleton(methods.Object);
            services.AddSingleton(checkout.Object);
            services.AddSingleton(authentication.Object);
            services.AddSingleton<IQueryFailureNotifier>(new QueryFailureNotifier(Mock.Of<INotificationService>()));
        });
        return await renderer.RenderAsync<Cart>();
    }

    private sealed class Host : ComponentBase
    {
        [Parameter]
        public RenderFragment? Content { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder builder) => builder.AddContent(0, Content);
    }
}
