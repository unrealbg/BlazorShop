namespace BlazorShop.Tests.Infrastructure.PostgreSql
{
    using System.Net;
    using System.Net.Http.Json;

    using BlazorShop.Application.DTOs;
    using BlazorShop.Application.DTOs.Payment;
    using BlazorShop.Application.Services.Contracts.Payment;
    using BlazorShop.Application.Services.Payment;
    using BlazorShop.Domain.Contracts.Payment;
    using BlazorShop.Domain.Entities.Payment;

    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.DependencyInjection;

    using Xunit;

    using static RefreshEligibilityHttpTests;

    // Admin cancel (WP4b) through the real API, Identity, controllers and PostgreSQL. Kept in this
    // class so the CI PostgreSQL 16 filter runs these tests too.
    public sealed partial class CheckoutIdempotencyPostgreSqlTests
    {
        private const string CancelledAudit = "Order.Cancelled";
        private const string RejectedPaidAudit = "Order.CancelRejectedPaid";

        [Fact]
        public async Task AdminCancel_BankTransferOrder_ReleasesStockOnce_AndARepeatIsIdempotent()
        {
            var order = await PlaceBankTransferOrderAsync();
            await using var api = await IdentityHttpHost.CreateAsync(_database.ConnectionString);
            var admin = await api.LoginAsync(await api.CreateUserAsync("Admin"));

            using var first = await CancelAsync(api, admin, order.OrderId);
            using var repeat = await CancelAsync(api, admin, order.OrderId);

            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            var cancelled = await first.Content.ReadFromJsonAsync<ServiceResponse<GetOrder>>();
            Assert.True(cancelled!.Success);
            Assert.Equal("Cancelled", cancelled.Payload!.PaymentStatus);
            Assert.Equal("Cancelled", cancelled.Payload.OrderStatus);
            Assert.Equal(HttpStatusCode.OK, repeat.StatusCode);
            Assert.Equal("Order is already cancelled.", (await repeat.Content.ReadFromJsonAsync<ServiceResponse<GetOrder>>())!.Message);
            await AssertCancelledStateAsync(order.OrderId, order.ProductId, expectedStock: 2);
            await AssertAuditCountAsync(order.OrderId, CancelledAudit, 1);
            await using var context = _database.CreateContext();
            var entry = await context.AdminAuditLogs.SingleAsync(log => log.EntityId == order.OrderId.ToString());
            Assert.Contains("\"Source\":\"AdminLocal\"", entry.MetadataJson);
            Assert.Contains("\"ReleasedReservations\":1", entry.MetadataJson);
            Assert.False(string.IsNullOrWhiteSpace(entry.ActorUserId));
        }

        [Fact]
        public async Task AdminCancel_StripeOrderConfirmedExpired_ReleasesStockOnce_AndARepeatDoesNotCallStripe()
        {
            var placed = await PlaceAbandonedCardCheckoutAsync(StripePaymentRecoveryOutcome.Expired);
            await using var api = await CreateCardHostAsync(placed.Provider);
            var admin = await api.LoginAsync(await api.CreateUserAsync("Admin"));

            using var first = await CancelAsync(api, admin, placed.OrderId);
            using var repeat = await CancelAsync(api, admin, placed.OrderId);

            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            Assert.Equal(HttpStatusCode.OK, repeat.StatusCode);
            Assert.Single(placed.Provider.RecoveryCalls);
            await AssertSweptStateAsync(
                placed,
                PaymentTransactionStatus.Cancelled,
                OrderPaymentStatus.Cancelled,
                InventoryReservationStatus.Released,
                expectedStock: 2);
            await AssertCancelledStateAsync(placed.OrderId, placed.ProductId, expectedStock: 2);
            await AssertAuditCountAsync(placed.OrderId, CancelledAudit, 1);
            await using var context = _database.CreateContext();
            Assert.Contains(
                "\"Source\":\"StripeConfirmed\"",
                (await context.AdminAuditLogs.SingleAsync(log => log.EntityId == placed.OrderId.ToString())).MetadataJson);
        }

        [Fact]
        public async Task AdminCancel_StripeOrderPaidInStripe_IsAConflict_AndTheOrderIsMarkedPaidWithoutRestock()
        {
            var placed = await PlaceAbandonedCardCheckoutAsync(StripePaymentRecoveryOutcome.Paid);
            await using var api = await CreateCardHostAsync(placed.Provider);
            var admin = await api.LoginAsync(await api.CreateUserAsync("Admin"));

            using var response = await CancelAsync(api, admin, placed.OrderId);

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal(
                "Stripe confirmed this order was already paid. The order has been marked as Paid and cannot be cancelled.",
                (await response.Content.ReadFromJsonAsync<ServiceResponse<GetOrder>>())!.Message);
            await AssertSweptStateAsync(
                placed,
                PaymentTransactionStatus.Paid,
                OrderPaymentStatus.Paid,
                InventoryReservationStatus.Consumed,
                expectedStock: 1);
            await AssertAuditCountAsync(placed.OrderId, RejectedPaidAudit, 1);
            await AssertAuditCountAsync(placed.OrderId, CancelledAudit, 0);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task AdminCancel_StripeOrderNotConfirmedByStripe_IsAConflict_AndStockStaysReserved(bool withoutSessionId)
        {
            var placed = await PlaceAbandonedCardCheckoutAsync(StripePaymentRecoveryOutcome.Unresolved);
            if (withoutSessionId)
            {
                await using var context = _database.CreateContext();
                await context.PaymentTransactions.ExecuteUpdateAsync(setters => setters
                    .SetProperty(transaction => transaction.ProviderSessionId, (string?)null)
                    .SetProperty(transaction => transaction.ProviderPaymentIntentId, (string?)null));
            }

            await using var api = await CreateCardHostAsync(placed.Provider);
            var admin = await api.LoginAsync(await api.CreateUserAsync("Admin"));

            using var response = await CancelAsync(api, admin, placed.OrderId);

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Contains(
                "stock remains reserved",
                (await response.Content.ReadFromJsonAsync<ServiceResponse<GetOrder>>())!.Message,
                StringComparison.Ordinal);
            Assert.Equal(withoutSessionId ? 0 : 1, placed.Provider.RecoveryCalls.Count);
            await AssertStillReservedAsync(placed);
            await using var assertionContext = _database.CreateContext();
            Assert.Equal(OrderStatus.Pending, (await assertionContext.Orders.SingleAsync()).OrderStatus);
            // AdminAuditLogs is not reset between tests, so only this order's entries are checked.
            Assert.False(await assertionContext.AdminAuditLogs.AnyAsync(log => log.EntityId == placed.OrderId.ToString()));
        }

        [Fact]
        public async Task AdminCancel_RequiresTheAdminRole()
        {
            var order = await PlaceBankTransferOrderAsync();
            await using var api = await IdentityHttpHost.CreateAsync(_database.ConnectionString);
            var customer = await api.LoginAsync(await api.CreateUserAsync("User"));
            var admin = await api.LoginAsync(await api.CreateUserAsync("Admin"));

            using var anonymous = await api.SendRawAsync(
                new HttpRequestMessage(HttpMethod.Post, $"/api/admin/orders/{order.OrderId}/cancel"));
            using var forbidden = await CancelAsync(api, customer, order.OrderId);
            await using (var context = _database.CreateContext())
            {
                Assert.Equal(1, (await context.Products.FindAsync(order.ProductId))!.Quantity);
                Assert.Equal(OrderPaymentStatus.Pending, (await context.Orders.SingleAsync()).PaymentStatus);
            }

            using var allowed = await CancelAsync(api, admin, order.OrderId);

            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
            await AssertCancelledStateAsync(order.OrderId, order.ProductId, expectedStock: 2);
        }

        private async Task<(Guid OrderId, Guid ProductId)> PlaceBankTransferOrderAsync()
        {
            await _database.ResetDatabaseAsync();
            var productId = await SeedProductAsync(quantity: 2);
            var placed = await ExecuteAsync(
                CreateCheckout(PaymentMethodIds.BankTransfer, productId, quantity: 1),
                "customer-1",
                Guid.NewGuid());
            Assert.True(placed.Success, placed.Message);
            await using var context = _database.CreateContext();
            var order = await context.Orders.SingleAsync();
            Assert.Equal(OrderStatus.Confirmed, order.OrderStatus);
            Assert.Equal(OrderPaymentStatus.Pending, order.PaymentStatus);
            Assert.Equal(InventoryReservationStatus.Reserved, (await context.InventoryReservations.SingleAsync()).Status);
            Assert.Equal(1, (await context.Products.FindAsync(productId))!.Quantity);
            return (order.Id, productId);
        }

        private Task<IdentityHttpHost> CreateCardHostAsync(IPaymentService provider) => IdentityHttpHost.CreateAsync(
            _database.ConnectionString,
            configureServices: services => services.AddScoped<IPaymentService>(_ => provider),
            settings: new Dictionary<string, string?> { ["Stripe:Enabled"] = "true" });

        private static Task<HttpResponseMessage> CancelAsync(IdentityHttpHost api, Session session, Guid orderId) =>
            api.SendAsync(HttpMethod.Post, $"/api/admin/orders/{orderId}/cancel", session);

        private async Task AssertCancelledStateAsync(Guid orderId, Guid productId, int expectedStock)
        {
            await using var context = _database.CreateContext();
            var order = await context.Orders.SingleAsync(item => item.Id == orderId);
            Assert.Equal(OrderStatus.Cancelled, order.OrderStatus);
            Assert.Equal(OrderPaymentStatus.Cancelled, order.PaymentStatus);
            Assert.Equal(FulfillmentStatus.NotStarted, order.FulfillmentStatus);
            Assert.All(
                await context.InventoryReservations.Where(reservation => reservation.OrderId == orderId).ToListAsync(),
                reservation => Assert.Equal(InventoryReservationStatus.Released, reservation.Status));
            Assert.Equal(expectedStock, (await context.Products.FindAsync(productId))!.Quantity);
        }

        private async Task AssertAuditCountAsync(Guid orderId, string action, int expected)
        {
            await using var context = _database.CreateContext();
            Assert.Equal(
                expected,
                await context.AdminAuditLogs.CountAsync(log => log.EntityType == "Order"
                    && log.EntityId == orderId.ToString()
                    && log.Action == action));
        }
    }
}
