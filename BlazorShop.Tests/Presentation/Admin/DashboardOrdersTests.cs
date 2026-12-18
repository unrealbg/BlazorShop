namespace BlazorShop.Tests.Presentation.Admin;

using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using BlazorShop.Web.Pages.Admin;
using BlazorShop.Web.Services.Contracts;
using BlazorShop.Web.Shared.Models;
using BlazorShop.Web.Shared.Models.Admin.Orders;
using BlazorShop.Web.Shared.Models.Payment;
using BlazorShop.Web.Shared.Services.Contracts;
using BlazorShop.Web.Shared.Toast;
using Moq;
using Xunit;

public sealed class DashboardOrdersTests : IAsyncDisposable
{
    private sealed class TestDashboard : Dashboard, IAsyncDisposable
    {
        public int Reloads { get; private set; }
        protected override void BuildRenderTree(RenderTreeBuilder builder) { }
        public new ValueTask DisposeAsync() => ValueTask.CompletedTask;
        protected override Task OnInitializedAsync()
        {
            Reloads++;
            return Task.CompletedTask;
        }
    }

    // The test renderer supplies a real render handle without rendering child components.
#pragma warning disable BL0006
    private sealed class TestRenderer(IServiceProvider services) : Renderer(services, NullLoggerFactory.Instance)
    {
        public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();
        public void Attach(IComponent component) => AssignRootComponentId(component);
        public ValueTask CloseAsync() => DisposeAsync();
        protected override Task UpdateDisplayAsync(in RenderBatch renderBatch) => Task.CompletedTask;
        protected override void HandleException(Exception exception) => throw new InvalidOperationException("Render failed", exception);
    }
#pragma warning restore BL0006

    private readonly ServiceProvider services = new ServiceCollection().BuildServiceProvider();
    private readonly TestRenderer renderer;
    private readonly Mock<IAdminOrderService> orders = new(MockBehavior.Strict);
    private readonly Mock<IToastService> toasts = new();
    private readonly TestDashboard dashboard = new();
    private readonly List<(int Page, int Size)> calls = [];

    public DashboardOrdersTests()
    {
        renderer = new TestRenderer(services);
        renderer.Attach(dashboard);
        var notifier = new Mock<IQueryFailureNotifier>();
        notifier.Setup(n => n.TryNotifyFailure(
            It.IsAny<QueryResult<PagedResult<GetOrder>>>(), "Orders", ToastPosition.TopRight, false))
            .Returns((QueryResult<PagedResult<GetOrder>> result, string _, ToastPosition _, bool _) => !result.Success);
        SetProperty("AdminOrderService", orders.Object);
        SetProperty("QueryFailureNotifier", notifier.Object);
        SetProperty("ToastService", toasts.Object);
    }

    [Fact]
    public async Task MultiplePages_CountAllUniqueOrdersAndOnlyPaidRevenue()
    {
        var first = Enumerable.Range(1, 100).Select(i => Order(i)).ToArray();
        var second = new[] { first[0], Order(101), Order(250, paid: false) };
        Pages(q => Page(q, 103, q.PageNumber == 1 ? first : second));

        await Invoke("LoadOrdersAsync");

        Assert.Equal(new[] { (1, 100), (2, 100) }, calls);
        Assert.Equal(102, Get<int>("_countOrders"));
        Assert.Equal(5151m, Get<decimal>("_totalRevenue"));
        Assert.Null(Get<string?>("_ordersError"));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(300, false)]
    public async Task PageLoop_StopsOnZeroTotalPagesOrEmptyItems(int count, bool hasItem)
    {
        Pages(q => Page(q, count, hasItem ? [Order(5)] : []));
        await Invoke("LoadOrdersAsync");
        Assert.Equal(new[] { (1, 100) }, calls);
        Assert.Equal(hasItem ? 1 : 0, Get<List<GetOrder>>("_orders").Count);
        Assert.False(Get<bool>("_ordersLoading"));
    }

    [Fact]
    public async Task PageTwoFailure_DiscardsPartialRevenueAndClearsPreviousLoad()
    {
        var fail = false;
        Pages(q => !fail ? Page(q, 1, [Order(25)]) :
            q.PageNumber == 1 ? Page(q, 101, [Order(99)]) :
            QueryResult<PagedResult<GetOrder>>.Failed("Page two unavailable"));
        await Invoke("LoadOrdersAsync");
        Assert.Equal(25m, Get<decimal>("_totalRevenue"));

        fail = true;
        await Invoke("LoadOrdersAsync");

        Assert.Equal(new[] { (1, 100), (1, 100), (2, 100) }, calls);
        Assert.NotEmpty(Get<string?>("_ordersError") ?? "");
        Assert.Equal(0m, Get<decimal>("_totalRevenue"));
        Assert.Empty(Get<List<GetOrder>>("_orders"));
        Assert.False(Get<bool>("_ordersLoading"));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Save_PassesEditedFieldsAndReloadsWhenAnyWritePersisted(bool trackingSucceeds, bool shippingSucceeds)
    {
        var order = Order(10);
        var trace = new List<string>();
        SetField("_editOrder", order);
        SetField("_showEdit", true);
        SetField("_carrier", "Carrier QA");
        SetField("_trackingNumber", "QA-123");
        SetField("_trackingUrl", "https://example.test/QA-123");
        SetField("_shippingStatus", "Shipped");

        orders.Setup(s => s.UpdateTrackingAsync(order.Id, It.Is<UpdateTrackingRequest>(r =>
                r.Carrier == "Carrier QA" && r.TrackingNumber == "QA-123" && r.TrackingUrl == "https://example.test/QA-123")))
            .Callback(() => trace.Add("tracking"))
            .ReturnsAsync(new ServiceResponse<GetOrder>(trackingSucceeds, trackingSucceeds ? null! : "Tracking rejected."));
        orders.Setup(s => s.UpdateShippingStatusAsync(order.Id, It.Is<UpdateShippingStatusRequest>(r =>
                r.FulfillmentStatus == "Shipped")))
            .Callback(() => trace.Add("shipping"))
            .ReturnsAsync(new ServiceResponse<GetOrder>(shippingSucceeds, shippingSucceeds ? null! : "Payment needs attention."));

        await Invoke("SaveEditAsync");

        var both = trackingSucceeds && shippingSucceeds;
        var partial = trackingSucceeds != shippingSucceeds;
        Assert.Equal(new[] { "tracking", "shipping" }, trace);
        Assert.False(Get<bool>("_showEdit"));
        Assert.Equal(both || partial ? 1 : 0, dashboard.Reloads);
        toasts.Verify(t => t.ShowSuccessToast("Saved", "Success", 5000), both ? Times.Once() : Times.Never());
        toasts.Verify(t => t.ShowErrorToast("Failed to save", "Error", 5000), !trackingSucceeds && !shippingSucceeds ? Times.Once() : Times.Never());
        toasts.Verify(t => t.ShowWarningToast(
            "Tracking saved, but the shipping status was not updated. Payment needs attention.", "Warning", 5000),
            trackingSucceeds && !shippingSucceeds ? Times.Once() : Times.Never());
        toasts.Verify(t => t.ShowWarningToast(
            "Shipping status saved, but tracking was not updated. Tracking rejected.", "Warning", 5000),
            !trackingSucceeds && shippingSucceeds ? Times.Once() : Times.Never());
    }

    private static GetOrder Order(decimal amount, bool paid = true) => new()
    {
        Id = Guid.NewGuid(), Reference = $"QA-{amount}", CreatedOn = DateTime.UtcNow,
        PaymentStatus = paid ? "Paid" : "Pending", TotalAmount = amount
    };

    private static QueryResult<PagedResult<GetOrder>> Page(AdminOrderQuery query, int count,
        IReadOnlyList<GetOrder> orders, int size = 100) => QueryResult<PagedResult<GetOrder>>.Succeeded(
            new PagedResult<GetOrder> { PageNumber = query.PageNumber, PageSize = size, TotalCount = count, Items = orders });

    private void Pages(Func<AdminOrderQuery, QueryResult<PagedResult<GetOrder>>> result)
    {
        orders.Setup(s => s.GetAsync(It.IsAny<AdminOrderQuery>())).Returns((AdminOrderQuery query) =>
        {
            calls.Add((query.PageNumber, query.PageSize));
            return Task.FromResult(result(query));
        });
    }

    private const BindingFlags InstancePrivate = BindingFlags.Instance | BindingFlags.NonPublic;
    private void SetProperty(string name, object value) => typeof(Dashboard).GetProperty(name, InstancePrivate)!.SetValue(dashboard, value);
    private void SetField(string name, object value) => typeof(Dashboard).GetField(name, InstancePrivate)!.SetValue(dashboard, value);
    private T Get<T>(string name) => (T)typeof(Dashboard).GetField(name, InstancePrivate)!.GetValue(dashboard)!;
    private Task Invoke(string name) => renderer.Dispatcher.InvokeAsync(() =>
        (Task)typeof(Dashboard).GetMethod(name, InstancePrivate)!.Invoke(dashboard, null)!);

    public async ValueTask DisposeAsync()
    {
        await renderer.CloseAsync();
        await services.DisposeAsync();
    }
}
