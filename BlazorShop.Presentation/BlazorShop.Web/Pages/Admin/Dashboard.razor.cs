namespace BlazorShop.Web.Pages.Admin
{
    using System;
    using System.Linq;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Threading.Tasks;
    using BlazorShop.Web.Shared;
    using BlazorShop.Web.Shared.Models;
    using BlazorShop.Web.Shared.Models.Admin.Orders;
    using BlazorShop.Web.Shared.Models.Payment;
    using BlazorShop.Web.Shared.Models.Analytics;
    using BlazorShop.Web.Shared.Services.Contracts;
    using BlazorShop.Web.Services;
    using BlazorShop.Web.Interop;
    using Microsoft.AspNetCore.Components;

    public partial class Dashboard : ComponentBase, IAsyncDisposable
    {
        private const int OrdersPageSize = 100;
        private const string OrdersLoadError = "We couldn't load orders right now. Please try again.";

        // --obs-accent; a canvas cannot resolve CSS variables.
        private const string ChartLineColor = "#2563EB";
        private const string ChartFillColor = "rgba(37,99,235,0.12)";

        private List<GetOrder> _orders = new();
        private bool _ordersLoading;
        private string? _ordersError;
        private List<GetOrder> _recentOrders = new();
        private decimal _totalRevenue;
        private decimal _todayRevenue;
        private int _countOrders;
        private int _pendingCount;
        private int _shippedCount;
        private int _inTransitCount;
        private int _ofdCount;
        private int _deliveredCount;

        private string _statusFilter = string.Empty;
        private string _refQuery = string.Empty;
        private DateTime? _fromDate;
        private DateTime? _toDate;
        private string _sortColumn = "CreatedOn";
        private bool _sortAsc = false;
        private List<GetOrder> _displayOrders = new();

        private List<(string Name, int Quantity, decimal Revenue)> _topProducts = new();

        private MetricsSeriesModel? _salesSeries;
        private MetricsSeriesModel? _trafficSeries;
        private bool _metricsLoading;
        private string? _metricsError;
        private string _metricsGranularity = "day";
        private DateTime _metricsFrom = DateTime.UtcNow.Date.AddDays(-13);
        private DateTime _metricsTo = DateTime.UtcNow.Date;

        private bool _showEdit;
        private GetOrder? _editOrder;
        private string _carrier = string.Empty;
        private string _trackingNumber = string.Empty;
        private string _trackingUrl = string.Empty;
        private string _shippingStatus = "NotStarted";

        [Inject] private IAppJsInterop JsInterop { get; set; } = default!;
        [Inject] private IMetricsClient MetricsClient { get; set; } = default!;
        [Inject] private IAdminOrderService AdminOrderService { get; set; } = default!;

        protected override async Task OnInitializedAsync()
        {
            await LoadOrdersAsync();
            await LoadMetricsAsync();
        }

        private async Task LoadOrdersAsync()
        {
            _ordersLoading = true;
            _ordersError = null;

            // The dashboard totals cover every order, read page by page through the admin orders
            // API (bounded pages, admin-only), newest first.
            var loaded = new Dictionary<Guid, GetOrder>();
            for (var pageNumber = 1; ; pageNumber++)
            {
                var pageResult = await this.AdminOrderService.GetAsync(new AdminOrderQuery { PageNumber = pageNumber, PageSize = OrdersPageSize });
                if (this.QueryFailureNotifier.TryNotifyFailure(pageResult, "Orders", showToast: false))
                {
                    loaded.Clear();
                    _ordersError = FeedbackMessageResolver.ResolveQueryFailure(pageResult, OrdersLoadError);
                    break;
                }

                var page = pageResult.Data;
                foreach (var order in page?.Items ?? [])
                {
                    loaded.TryAdd(order.Id, order);
                }

                if (page is null || page.Items.Count == 0 || pageNumber >= page.TotalPages)
                {
                    break;
                }
            }

            _orders = loaded.Values.ToList();

            ComputeStats();
            ApplyFilters();
            BuildTopProducts();
            _ordersLoading = false;
        }

        private void ComputeStats()
        {
            _countOrders = _orders.Count;
            _totalRevenue = _orders
                .Where(o => string.Equals(o.PaymentStatus, "Paid", StringComparison.Ordinal))
                .Sum(o => o.TotalAmount);
            var today = DateTime.UtcNow.Date;
            _todayRevenue = _orders
                .Where(o => o.CreatedOn.Date == today
                    && string.Equals(o.PaymentStatus, "Paid", StringComparison.Ordinal))
                .Sum(o => o.TotalAmount);
            _pendingCount = _orders.Count(o => string.Equals(o.FulfillmentStatus, "NotStarted", StringComparison.OrdinalIgnoreCase));
            _shippedCount = _orders.Count(o => string.Equals(o.FulfillmentStatus, "Shipped", StringComparison.OrdinalIgnoreCase));
            _inTransitCount = _orders.Count(o => string.Equals(o.FulfillmentStatus, "InTransit", StringComparison.OrdinalIgnoreCase));
            _ofdCount = _orders.Count(o => string.Equals(o.FulfillmentStatus, "OutForDelivery", StringComparison.OrdinalIgnoreCase));
            _deliveredCount = _orders.Count(o => string.Equals(o.FulfillmentStatus, "Delivered", StringComparison.OrdinalIgnoreCase));
            _recentOrders = _orders.OrderByDescending(o => o.CreatedOn).Take(50).ToList();
        }

        private void ApplyFilters()
        {
            IEnumerable<GetOrder> q = _recentOrders;
            if (!string.IsNullOrWhiteSpace(_statusFilter))
                q = q.Where(o => string.Equals(o.FulfillmentStatus, _statusFilter, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(_refQuery))
                q = q.Where(o => o.Reference.Contains(_refQuery, StringComparison.OrdinalIgnoreCase));
            if (_fromDate.HasValue)
                q = q.Where(o => o.CreatedOn.Date >= _fromDate.Value.Date);
            if (_toDate.HasValue)
                q = q.Where(o => o.CreatedOn.Date <= _toDate.Value.Date);

            q = (_sortColumn, _sortAsc) switch
            {
                ("Reference", true) => q.OrderBy(o => o.Reference),
                ("Reference", false) => q.OrderByDescending(o => o.Reference),
                ("TotalAmount", true) => q.OrderBy(o => o.TotalAmount),
                ("TotalAmount", false) => q.OrderByDescending(o => o.TotalAmount),
                ("FulfillmentStatus", true) => q.OrderBy(o => o.FulfillmentStatus),
                ("FulfillmentStatus", false) => q.OrderByDescending(o => o.FulfillmentStatus),
                ("CreatedOn", true) => q.OrderBy(o => o.CreatedOn),
                _ => q.OrderByDescending(o => o.CreatedOn)
            };

            _displayOrders = q.Take(10).ToList();
            StateHasChanged();
        }

        private void SortBy(string column)
        {
            if (_sortColumn == column)
            {
                _sortAsc = !_sortAsc;
            }
            else
            {
                _sortColumn = column;
                _sortAsc = false;
            }
            ApplyFilters();
        }

        private void BuildTopProducts()
        {
            _topProducts = _orders
                .Where(o => string.Equals(o.PaymentStatus, "Paid", StringComparison.Ordinal))
                .SelectMany(o => o.Lines)
                .GroupBy(l => l.ProductName ?? "(Unknown)")
                .Select(g => (Name: g.Key, Quantity: g.Sum(x => x.Quantity), Revenue: g.Sum(x => x.LineTotal)))
                .OrderByDescending(x => x.Revenue)
                .Take(5)
                .ToList();
        }

        private void OpenEdit(GetOrder order)
        {
            _editOrder = order;
            _carrier = order.ShippingCarrier ?? string.Empty;
            _trackingNumber = order.TrackingNumber ?? string.Empty;
            _trackingUrl = order.TrackingUrl ?? string.Empty;
            _shippingStatus = order.FulfillmentStatus ?? "NotStarted";
            _showEdit = true;
        }

        private static IReadOnlyList<string> GetAllowedFulfillmentStatuses(GetOrder? order)
        {
            if (order is null)
            {
                return ["NotStarted"];
            }

            var eligible = string.Equals(order.OrderStatus, "Confirmed", StringComparison.Ordinal)
                && (string.Equals(order.PaymentMethod, "CashOnDelivery", StringComparison.Ordinal)
                    || string.Equals(order.PaymentStatus, "Paid", StringComparison.Ordinal));
            if (!eligible)
            {
                return [order.FulfillmentStatus];
            }

            return order.FulfillmentStatus switch
            {
                "NotStarted" => ["NotStarted", "Shipped"],
                "Shipped" => ["Shipped", "InTransit"],
                "InTransit" => ["InTransit", "OutForDelivery", "Delivered"],
                "OutForDelivery" => ["OutForDelivery", "Delivered"],
                _ => [order.FulfillmentStatus],
            };
        }

        private async Task SaveEditAsync()
        {
            if (_editOrder is null) return;
            // Audited admin endpoints, as on the Orders page.
            var tRes = await this.AdminOrderService.UpdateTrackingAsync(_editOrder.Id, new UpdateTrackingRequest { Carrier = _carrier, TrackingNumber = _trackingNumber, TrackingUrl = _trackingUrl });
            var sRes = await this.AdminOrderService.UpdateShippingStatusAsync(_editOrder.Id, new UpdateShippingStatusRequest { FulfillmentStatus = _shippingStatus });

            _showEdit = false;

            if (tRes.Success && sRes.Success)
            {
                this.ToastService.ShowSuccessToast("Saved");
                await OnInitializedAsync();
            }
            else if (tRes.Success || sRes.Success)
            {
                // The two writes are separate: one may already be persisted. Say which part was
                // saved and reload the authoritative order data instead of keeping stale rows.
                var failed = tRes.Success ? sRes : tRes;
                var detail = string.IsNullOrWhiteSpace(failed.Message) ? string.Empty : $" {failed.Message}";
                this.ToastService.ShowWarningToast(tRes.Success
                    ? $"Tracking saved, but the shipping status was not updated.{detail}"
                    : $"Shipping status saved, but tracking was not updated.{detail}");
                await OnInitializedAsync();
            }
            else
            {
                this.ToastService.ShowErrorToast("Failed to save");
            }
        }

        private async Task LoadMetricsAsync()
        {
            _metricsLoading = true;
            _metricsError = null;
            StateHasChanged();

            try
            {
                var filter = new MetricsFilterModel
                {
                    From = _metricsFrom,
                    To = _metricsTo,
                    Granularity = _metricsGranularity
                };

                var salesTask = MetricsClient.GetSalesAsync(filter);
                var trafficTask = MetricsClient.GetTrafficAsync(filter);
                await Task.WhenAll(salesTask, trafficTask);

                _salesSeries = salesTask.Result;
                _trafficSeries = trafficTask.Result;

                if (_salesSeries is null || _trafficSeries is null)
                {
                    _salesSeries = null;
                    _trafficSeries = null;
                    _metricsError = "Analytics data is unavailable right now. Try again.";
                    return;
                }

                await RenderChartsAsync();
            }
            catch
            {
                _metricsError = "Analytics data is unavailable right now. Try again.";
            }
            finally
            {
                _metricsLoading = false;
                StateHasChanged();
            }
        }

        private Task RetryLoadOrdersAsync()
        {
            return LoadOrdersAsync();
        }

        private Task RetryLoadMetricsAsync()
        {
            return LoadMetricsAsync();
        }

        private async Task RenderChartsAsync()
        {
            if (_salesSeries is not null)
            {
                var labels = BuildLabels(_salesSeries);
                var values = _salesSeries.Points.Select(p => p.Value).ToArray();
                await JsInterop.RenderLineChartAsync(
                    "salesChart",
                    labels,
                    values,
                    new ChartSeriesOptions(
                        "Revenue (€)",
                        ChartLineColor,
                        ChartFillColor,
                        Tension: 0.3,
                        BorderWidth: 2,
                        PointRadius: 2,
                        Fill: true));
            }

            if (_trafficSeries is not null)
            {
                var labels = BuildLabels(_trafficSeries);
                var values = _trafficSeries.Points.Select(p => p.Value).ToArray();
                await JsInterop.RenderLineChartAsync(
                    "trafficChart",
                    labels,
                    values,
                    new ChartSeriesOptions(
                        "Newsletter sign-ups",
                        ChartLineColor,
                        ChartFillColor,
                        Tension: 0.3,
                        BorderWidth: 2,
                        PointRadius: 2,
                        Fill: true));
            }
        }

        private static string[] BuildLabels(MetricsSeriesModel series)
        {
            return series.Points
                .Select(point => FormatLabel(point.PeriodStart, series.Granularity))
                .ToArray();
        }

        private static string FormatLabel(DateTime timestamp, string? granularity)
        {
            var token = granularity?.ToLowerInvariant();
            return token switch
            {
                "week" => $"W{ISOWeek.GetWeekOfYear(timestamp)}",
                "month" => timestamp.ToString("MMM yyyy", CultureInfo.InvariantCulture),
                _ => timestamp.ToString("dd MMM", CultureInfo.InvariantCulture)
            };
        }

        private async Task ApplyQuickRangeAsync(int days)
        {
            if (days <= 0)
            {
                return;
            }

            _metricsTo = DateTime.UtcNow.Date;
            _metricsFrom = _metricsTo.AddDays(-(days - 1));
            await LoadMetricsAsync();
        }

        private async Task OnMetricsDateChangedAsync(ChangeEventArgs args, bool isStart)
        {
            if (!DateTime.TryParse(args.Value?.ToString(), out var parsed))
            {
                return;
            }

            var normalized = DateTime.SpecifyKind(parsed.Date, DateTimeKind.Utc);

            if (isStart)
            {
                _metricsFrom = normalized;
            }
            else
            {
                _metricsTo = normalized;
            }

            if (_metricsFrom > _metricsTo)
            {
                ToastService.ShowErrorToast("Invalid date range.");
                return;
            }

            await LoadMetricsAsync();
        }

        private async Task OnGranularityChangedAsync(ChangeEventArgs args)
        {
            var value = args.Value?.ToString();
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            _metricsGranularity = value;
            await LoadMetricsAsync();
        }

        private string GetMetricsRangeLabel()
        {
            return $"{_metricsFrom.ToLocalTime():dd MMM} - {_metricsTo.ToLocalTime():dd MMM}";
        }

        private static string FormatTrend(decimal value)
        {
            if (value > 0)
            {
                return $"+{value:F1}%";
            }

            if (value < 0)
            {
                return $"{value:F1}%";
            }

            return "0%";
        }

        private static string GetTrendClass(decimal value)
        {
            if (value > 0)
            {
                return "v2-status v2-status-success";
            }

            if (value < 0)
            {
                return "v2-status v2-status-danger";
            }

            return "v2-status";
        }

        private bool IsQuickRangeSelected(int days)
        {
            var span = (_metricsTo.Date - _metricsFrom.Date).TotalDays + 1;
            return Math.Abs(span - days) < 0.1;
        }

        private async Task ExportCsvAsync()
        {
            var header = "Created,Reference,OrderStatus,PaymentStatus,FulfillmentStatus,Total,Currency,Tracking";
            var lines = _orders.Select(o => string.Join(',',
                o.CreatedOn.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
                Escape(o.Reference),
                Escape(o.OrderStatus),
                Escape(o.PaymentStatus),
                Escape(o.FulfillmentStatus),
                o.TotalAmount.ToString("F2"),
                Escape(o.Currency),
                Escape(!string.IsNullOrWhiteSpace(o.TrackingUrl) ? o.TrackingUrl! : o.TrackingNumber ?? "")));
            var csv = string.Join("\n", new[] { header }.Concat(lines));
            await JsInterop.DownloadFileAsync($"orders_{DateTime.UtcNow:yyyyMMddHHmm}.csv", csv, "text/csv;charset=utf-8");
        }

        public async ValueTask DisposeAsync()
        {
            if (JsInterop is null)
            {
                return;
            }

            await JsInterop.DisposeChartAsync("salesChart");
            await JsInterop.DisposeChartAsync("trafficChart");
        }

        private static string Escape(string? s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var needs = s.Contains('"') || s.Contains(',') || s.Contains('\n');
            s = s.Replace("\"", "\"\"");
            return needs ? $"\"{s}\"" : s;
        }
    }
}
