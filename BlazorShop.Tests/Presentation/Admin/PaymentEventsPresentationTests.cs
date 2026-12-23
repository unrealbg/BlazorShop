namespace BlazorShop.Tests.Presentation.Admin;

using System.Reflection;
using BlazorShop.Web.Components.Shared;
using BlazorShop.Web.Layout;
using BlazorShop.Web.Pages.Admin;
using BlazorShop.Web.Shared;
using BlazorShop.Web.Shared.Models;
using BlazorShop.Web.Shared.Models.Admin.PaymentEvents;
using BlazorShop.Web.Shared.Services.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

// Admin UI for Stripe payment events requiring attention (WP5b).
public sealed class PaymentEventsPresentationTests
{
    private const string Script = "<script>alert('x')</script>";

    [Fact]
    public void PaymentEventsPage_IsAnAdminOnlyRoute()
    {
        var route = typeof(PaymentEvents).GetCustomAttributes<RouteAttribute>().Single();
        var authorize = typeof(PaymentEvents).GetCustomAttributes<AuthorizeAttribute>().Single();

        Assert.Equal("/admin/payment-events", route.Template);
        Assert.Equal(Constant.Administration.AdminRole, authorize.Roles);
        Assert.Equal("Admin", authorize.Roles);
    }

    [Theory]
    [InlineData("BlazorShop.Presentation/BlazorShop.Web/Pages/Admin/PaymentEvents.razor")]
    [InlineData("BlazorShop.Presentation/BlazorShop.Web/Pages/Admin/Orders.razor")]
    [InlineData("BlazorShop.Presentation/BlazorShop.Web/Layout/AdminNavigation.razor")]
    public void AttentionUi_NeverRendersRawMarkupOrUsesBrowserConfirm(string path)
    {
        var markup = ReadRepositoryFile(path);

        Assert.DoesNotContain("MarkupString", markup);
        Assert.DoesNotContain("confirm(", markup);
    }

    [Fact]
    public async Task PaymentEventsPage_RendersServerTextAsPlainText_AndMarksUnlinkedEvents()
    {
        var service = new Mock<IAdminPaymentEventService>();
        service.Setup(item => item.GetAsync(AdminPaymentEventStatus.Unresolved, 1, 20))
            .ReturnsAsync(QueryResult<PagedResult<AdminPaymentEventDto>>.Succeeded(new PagedResult<AdminPaymentEventDto>
            {
                Items =
                [
                    new AdminPaymentEventDto
                    {
                        Id = Guid.NewGuid(),
                        ProviderEventId = $"evt_{Script}",
                        EventType = "checkout.session.completed",
                        Outcome = "RequiresAttention",
                        FailureReason = $"Amount mismatch {Script}",
                        ReceivedOn = DateTime.UtcNow,
                    },
                    new AdminPaymentEventDto
                    {
                        Id = Guid.NewGuid(),
                        ProviderEventId = "evt_resolved",
                        EventType = "checkout.session.async_payment_failed",
                        Outcome = "RequiresAttention",
                        OrderReference = "ORDER-42",
                        ExpectedAmountMinor = 2550,
                        Currency = "EUR",
                        ReceivedOn = DateTime.UtcNow,
                        ResolvedOn = DateTime.UtcNow,
                        ResolvedByUserId = "admin-1",
                        ResolutionNote = $"Refunded {Script}",
                    },
                ],
                PageNumber = 1,
                PageSize = 20,
                TotalCount = 2,
            }));
        service.Setup(item => item.GetCountAsync(AdminPaymentEventStatus.Unresolved))
            .ReturnsAsync(QueryResult<AdminPaymentEventCountDto>.Succeeded(new AdminPaymentEventCountDto { Status = "unresolved", Count = 1 }));

        var html = await RenderAsync<PaymentEvents>(service.Object);

        Assert.DoesNotContain(Script, html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.Contains("Unlinked", html);
        Assert.Contains("ORDER-42", html);
        Assert.Contains("EUR 25.50", html);
        Assert.Contains("Unresolved: <b>1</b>", html);
        // Only the unresolved event offers Resolve.
        Assert.Equal(1, html.Split(">Resolve</button>").Length - 1);
        Assert.Contains("does not refund, charge or restock anything", html);
    }

    [Fact]
    public async Task Navigation_ShowsTheUnresolvedCountBadge()
    {
        var service = new Mock<IAdminPaymentEventService>();
        service.Setup(item => item.GetCountAsync(AdminPaymentEventStatus.Unresolved))
            .ReturnsAsync(QueryResult<AdminPaymentEventCountDto>.Succeeded(new AdminPaymentEventCountDto { Status = "unresolved", Count = 3 }));

        var html = await RenderAsync<AdminNavigation>(service.Object);

        Assert.Contains("href=\"/admin/payment-events\"", html);
        Assert.Contains(">3<span class=\"sr-only\"> unresolved</span>", html);
    }

    [Fact]
    public async Task Navigation_StaysIntactWhenTheCountFails()
    {
        var service = new Mock<IAdminPaymentEventService>();
        service.Setup(item => item.GetCountAsync(AdminPaymentEventStatus.Unresolved))
            .ThrowsAsync(new HttpRequestException("API unavailable"));

        var html = await RenderAsync<AdminNavigation>(service.Object);

        foreach (var path in new[] { "/admin", "/admin/orders", "/admin/audit", "/admin/payment-events" })
        {
            Assert.Contains($"href=\"{path}\"", html);
        }

        Assert.DoesNotContain("unresolved", html);
    }

    [Fact]
    public void OrdersPage_FlagsOrdersRequiringPaymentAttention_AndLinksToPaymentEvents()
    {
        var page = ReadRepositoryFile("BlazorShop.Presentation/BlazorShop.Web/Pages/Admin/Orders.razor");

        Assert.Contains("@if (o.RequiresPaymentAttention)", page);
        Assert.Contains("@if (_detailsOrder.RequiresPaymentAttention)", page);
        Assert.Contains("Fulfillment is blocked until it is resolved", page);
        Assert.Equal(2, page.Split("href=\"/admin/payment-events\"").Length - 1);
        // Selectors the admin orders E2E flow relies on are unchanged.
        Assert.Contains("Payment: <b>@o.PaymentStatus</b>", page);
        Assert.Contains("@onclick=\"() => OpenDetailsDialog(o)\">Details</button>", page);
        Assert.Contains("@onclick=\"() => OpenTrackDialog(o)\">Edit</button>", page);
    }

    private static async Task<string> RenderAsync<TComponent>(IAdminPaymentEventService paymentEvents)
        where TComponent : IComponent
    {
        await using var services = CreateServices(paymentEvents, typeof(TComponent), typeof(AdminDialog));
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<TComponent>()).ToHtmlString());
    }

    // Every injected dependency is a loose mock except the payment event service under test.
    private static ServiceProvider CreateServices(IAdminPaymentEventService paymentEvents, params Type[] components)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton(paymentEvents);
        foreach (var property in components
            .SelectMany(component => component.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            .Where(property => property.GetCustomAttribute<InjectAttribute>() is not null)
            .Select(property => property.PropertyType)
            .Distinct())
        {
            if (property == typeof(NavigationManager) || property == typeof(IAdminPaymentEventService)) continue;
            var mock = (Mock)Activator.CreateInstance(typeof(Mock<>).MakeGenericType(property))!;
            services.AddSingleton(property, mock.Object);
        }

        services.AddSingleton<NavigationManager>(new TestNavigationManager());
        return services.BuildServiceProvider();
    }

    private static string ReadRepositoryFile(string relativePath)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BlazorShop.sln")))
        {
            directory = directory.Parent;
        }

        return File.ReadAllText(Path.Combine(directory?.FullName ?? throw new DirectoryNotFoundException("Repository root not found."), relativePath));
    }

    private sealed class TestNavigationManager : NavigationManager
    {
        public TestNavigationManager() => Initialize("https://example.test/", "https://example.test/admin/payment-events");

        protected override void NavigateToCore(string uri, bool forceLoad) => throw new NotSupportedException();
    }
}
