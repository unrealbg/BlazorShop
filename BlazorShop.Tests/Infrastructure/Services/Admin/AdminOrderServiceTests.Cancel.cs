namespace BlazorShop.Tests.Infrastructure.Services.Admin
{
    using BlazorShop.Application.DTOs;
    using BlazorShop.Application.DTOs.Admin.Audit;
    using BlazorShop.Application.Services.Contracts.Admin;
    using BlazorShop.Application.Services.Contracts.Payment;
    using BlazorShop.Application.Validations.Orders;
    using BlazorShop.Domain.Contracts.Payment;
    using BlazorShop.Domain.Entities.Payment;
    using BlazorShop.Infrastructure.Data;
    using BlazorShop.Infrastructure.Services.Admin;

    using Microsoft.EntityFrameworkCore;

    using Moq;

    using Xunit;

    // Admin cancel (WP4b): every branch, and the audit trail it leaves.
    public partial class AdminOrderServiceTests
    {
        [Fact]
        public async Task CancelOrderAsync_BankTransfer_ReleasesThroughTheInventoryTransition_AndAuditsOnce()
        {
            var harness = new CancelHarness();
            var order = await harness.SeedAsync(OrderPaymentMethod.BankTransfer, OrderStatus.Confirmed, reservations: 2);
            harness.Inventory
                .Setup(service => service.TransitionOrderAsync(order.Id, OrderPaymentStatus.Cancelled, InventoryReservationStatus.Released, It.IsAny<CancellationToken>()))
                .Returns(async () =>
                {
                    await harness.CancelLocallyAsync(order.Id, releaseReservations: true);
                    return new InventoryTransitionResult(InventoryTransitionOutcome.Applied);
                });

            var result = await harness.Service.CancelOrderAsync(order.Id);

            Assert.True(result.Success, result.Message);
            Assert.Equal(ServiceResponseType.Success, result.ResponseType);
            Assert.Equal("Cancelled", result.Payload!.OrderStatus);
            Assert.Equal("Cancelled", result.Payload.PaymentStatus);
            var entry = Assert.Single(harness.AuditEntries);
            Assert.Equal("Order.Cancelled", entry.Action);
            Assert.Equal("Order", entry.EntityType);
            Assert.Equal(order.Id.ToString(), entry.EntityId);
            Assert.Contains("\"PaymentMethod\":\"BankTransfer\"", entry.MetadataJson);
            Assert.Contains("\"PreviousPaymentStatus\":\"Pending\"", entry.MetadataJson);
            Assert.Contains("\"NewPaymentStatus\":\"Cancelled\"", entry.MetadataJson);
            Assert.Contains("\"Source\":\"AdminLocal\"", entry.MetadataJson);
            Assert.Contains("\"ReleasedReservations\":2", entry.MetadataJson);
            harness.Reconciler.VerifyNoOtherCalls();

            var repeat = await harness.Service.CancelOrderAsync(order.Id);

            Assert.True(repeat.Success);
            Assert.Equal("Order is already cancelled.", repeat.Message);
            Assert.Single(harness.AuditEntries);
            harness.Inventory.Verify(
                service => service.TransitionOrderAsync(It.IsAny<Guid>(), It.IsAny<OrderPaymentStatus>(), It.IsAny<InventoryReservationStatus>(), It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Fact]
        public async Task CancelOrderAsync_BankTransferCancelledConcurrently_IsIdempotentWithoutAudit()
        {
            var harness = new CancelHarness();
            var order = await harness.SeedAsync(OrderPaymentMethod.BankTransfer, OrderStatus.Confirmed);
            harness.Inventory
                .Setup(service => service.TransitionOrderAsync(order.Id, OrderPaymentStatus.Cancelled, InventoryReservationStatus.Released, It.IsAny<CancellationToken>()))
                .Returns(async () =>
                {
                    await harness.CancelLocallyAsync(order.Id, releaseReservations: true);
                    return new InventoryTransitionResult(InventoryTransitionOutcome.AlreadyApplied);
                });

            var result = await harness.Service.CancelOrderAsync(order.Id);

            Assert.True(result.Success);
            Assert.Equal("Cancelled", result.Payload!.PaymentStatus);
            Assert.Empty(harness.AuditEntries);
        }

        [Theory]
        [InlineData(InventoryTransitionOutcome.AlreadyApplied, ServiceResponseType.Conflict)]
        [InlineData(InventoryTransitionOutcome.InvalidTransition, ServiceResponseType.Conflict)]
        [InlineData(InventoryTransitionOutcome.OrderNotFound, ServiceResponseType.NotFound)]
        public async Task CancelOrderAsync_BankTransferTransitionNotApplied_FailsWithoutAudit(
            InventoryTransitionOutcome outcome,
            ServiceResponseType expected)
        {
            var harness = new CancelHarness();
            var order = await harness.SeedAsync(OrderPaymentMethod.BankTransfer, OrderStatus.Confirmed);
            harness.Inventory
                .Setup(service => service.TransitionOrderAsync(order.Id, OrderPaymentStatus.Cancelled, InventoryReservationStatus.Released, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new InventoryTransitionResult(outcome));

            var result = await harness.Service.CancelOrderAsync(order.Id);

            Assert.False(result.Success);
            Assert.Equal(expected, result.ResponseType);
            Assert.Empty(harness.AuditEntries);
        }

        [Fact]
        public async Task CancelOrderAsync_StripeConfirmedExpired_CancelsAndAuditsOnce()
        {
            var harness = new CancelHarness();
            var order = await harness.SeedAsync(OrderPaymentMethod.Stripe, OrderStatus.Pending);
            var transactionId = Guid.NewGuid();
            harness.Reconciler
                .Setup(service => service.ReconcileAsync(order.Id, It.IsAny<CancellationToken>()))
                .Returns(async () =>
                {
                    await harness.CancelLocallyAsync(order.Id, releaseReservations: true);
                    return new StripeOrderReconciliationResult(
                        StripeOrderReconciliationOutcome.ReconciledCancelled,
                        order.Id,
                        transactionId,
                        PaymentTransactionStatus.Cancelled);
                });

            var result = await harness.Service.CancelOrderAsync(order.Id);
            var repeat = await harness.Service.CancelOrderAsync(order.Id);

            Assert.True(result.Success, result.Message);
            Assert.Equal("Cancelled", result.Payload!.OrderStatus);
            var entry = Assert.Single(harness.AuditEntries);
            Assert.Equal("Order.Cancelled", entry.Action);
            Assert.Contains("\"PaymentMethod\":\"Stripe\"", entry.MetadataJson);
            Assert.Contains("\"PreviousPaymentStatus\":\"Pending\"", entry.MetadataJson);
            Assert.Contains("\"NewPaymentStatus\":\"Cancelled\"", entry.MetadataJson);
            Assert.Contains("\"Source\":\"StripeConfirmed\"", entry.MetadataJson);
            Assert.Contains($"\"PaymentTransactionId\":\"{transactionId}\"", entry.MetadataJson);
            Assert.True(repeat.Success);
            Assert.Single(harness.AuditEntries);
            harness.Reconciler.Verify(service => service.ReconcileAsync(order.Id, It.IsAny<CancellationToken>()), Times.Once);
            harness.Inventory.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task CancelOrderAsync_StripeConfirmedPaid_IsAConflict_AndAuditsTheRejectedCancel()
        {
            var harness = new CancelHarness();
            var order = await harness.SeedAsync(OrderPaymentMethod.Stripe, OrderStatus.Pending);
            harness.Reconciler
                .Setup(service => service.ReconcileAsync(order.Id, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new StripeOrderReconciliationResult(
                    StripeOrderReconciliationOutcome.ReconciledPaid,
                    order.Id,
                    Guid.NewGuid(),
                    PaymentTransactionStatus.Paid));

            var result = await harness.Service.CancelOrderAsync(order.Id);

            Assert.False(result.Success);
            Assert.Equal(ServiceResponseType.Conflict, result.ResponseType);
            Assert.Equal(
                "Stripe confirmed this order was already paid. The order has been marked as Paid and cannot be cancelled.",
                result.Message);
            var entry = Assert.Single(harness.AuditEntries);
            Assert.Equal("Order.CancelRejectedPaid", entry.Action);
            Assert.Contains("\"NewPaymentStatus\":\"Paid\"", entry.MetadataJson);
            Assert.Contains("\"Source\":\"StripeConfirmed\"", entry.MetadataJson);
        }

        [Fact]
        public async Task CancelOrderAsync_StripeAlreadyCancelledElsewhere_IsIdempotentWithoutAudit()
        {
            var harness = new CancelHarness();
            var order = await harness.SeedAsync(OrderPaymentMethod.Stripe, OrderStatus.Pending);
            harness.Reconciler
                .Setup(service => service.ReconcileAsync(order.Id, It.IsAny<CancellationToken>()))
                .Returns(async () =>
                {
                    await harness.CancelLocallyAsync(order.Id, releaseReservations: true);
                    return new StripeOrderReconciliationResult(
                        StripeOrderReconciliationOutcome.AlreadyTerminal,
                        order.Id,
                        Guid.NewGuid(),
                        PaymentTransactionStatus.Cancelled);
                });

            var result = await harness.Service.CancelOrderAsync(order.Id);

            Assert.True(result.Success);
            Assert.Equal("Order is already cancelled.", result.Message);
            Assert.Empty(harness.AuditEntries);
        }

        [Fact]
        public async Task CancelOrderAsync_StripeAlreadyPaidElsewhere_IsAConflictWithoutAudit()
        {
            var harness = new CancelHarness();
            var order = await harness.SeedAsync(OrderPaymentMethod.Stripe, OrderStatus.Pending);
            harness.Reconciler
                .Setup(service => service.ReconcileAsync(order.Id, It.IsAny<CancellationToken>()))
                .Returns(async () =>
                {
                    await harness.UpdateAsync(order.Id, item =>
                    {
                        item.PaymentStatus = OrderPaymentStatus.Paid;
                        item.OrderStatus = OrderStatus.Confirmed;
                    });
                    return new StripeOrderReconciliationResult(
                        StripeOrderReconciliationOutcome.AlreadyTerminal,
                        order.Id,
                        Guid.NewGuid(),
                        PaymentTransactionStatus.Paid);
                });

            var result = await harness.Service.CancelOrderAsync(order.Id);

            Assert.False(result.Success);
            Assert.Equal(ServiceResponseType.Conflict, result.ResponseType);
            Assert.Contains("Its payment is Paid", result.Message);
            Assert.Empty(harness.AuditEntries);
        }

        [Theory]
        [InlineData(StripeOrderReconciliationOutcome.StillOpen, "still reports the card payment session as open")]
        [InlineData(StripeOrderReconciliationOutcome.Unresolved, "could not confirm the card payment status")]
        [InlineData(StripeOrderReconciliationOutcome.MissingProviderSession, "no recorded Stripe session")]
        [InlineData(StripeOrderReconciliationOutcome.MissingInitializationSnapshot, "stored Stripe checkout details")]
        [InlineData(StripeOrderReconciliationOutcome.StripeDisabled, "Card payments are disabled")]
        [InlineData(StripeOrderReconciliationOutcome.NotFound, "no Stripe payment record")]
        public async Task CancelOrderAsync_StripeUnconfirmed_IsAConflict_StockStaysReserved_AndNothingIsAudited(
            StripeOrderReconciliationOutcome outcome,
            string expectedMessage)
        {
            var harness = new CancelHarness();
            var order = await harness.SeedAsync(OrderPaymentMethod.Stripe, OrderStatus.Pending);
            harness.Reconciler
                .Setup(service => service.ReconcileAsync(order.Id, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new StripeOrderReconciliationResult(outcome, order.Id));

            var result = await harness.Service.CancelOrderAsync(order.Id);

            Assert.False(result.Success);
            Assert.Equal(ServiceResponseType.Conflict, result.ResponseType);
            Assert.Contains(expectedMessage, result.Message, StringComparison.Ordinal);
            Assert.Contains("stock remains reserved", result.Message, StringComparison.Ordinal);
            Assert.Empty(harness.AuditEntries);
            harness.Inventory.VerifyNoOtherCalls();
            Assert.Equal(OrderPaymentStatus.Pending, (await harness.ReadAsync(order.Id)).PaymentStatus);
        }

        [Theory]
        [InlineData(OrderPaymentMethod.CashOnDelivery, OrderPaymentStatus.Pending, FulfillmentStatus.NotStarted, "Cash-on-delivery")]
        [InlineData(OrderPaymentMethod.Stripe, OrderPaymentStatus.Paid, FulfillmentStatus.NotStarted, "payment is Paid")]
        [InlineData(OrderPaymentMethod.Stripe, OrderPaymentStatus.Failed, FulfillmentStatus.NotStarted, "payment is Failed")]
        [InlineData(OrderPaymentMethod.BankTransfer, OrderPaymentStatus.Pending, FulfillmentStatus.Shipped, "fulfillment has started")]
        public async Task CancelOrderAsync_IneligibleOrder_IsAConflictWithoutAnySideEffect(
            OrderPaymentMethod method,
            OrderPaymentStatus paymentStatus,
            FulfillmentStatus fulfillmentStatus,
            string expectedMessage)
        {
            var harness = new CancelHarness();
            var order = await harness.SeedAsync(method, OrderStatus.Confirmed, paymentStatus, fulfillmentStatus);

            var result = await harness.Service.CancelOrderAsync(order.Id);

            Assert.False(result.Success);
            Assert.Equal(ServiceResponseType.Conflict, result.ResponseType);
            Assert.Contains(expectedMessage, result.Message, StringComparison.Ordinal);
            Assert.Empty(harness.AuditEntries);
            harness.Inventory.VerifyNoOtherCalls();
            harness.Reconciler.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task CancelOrderAsync_UnknownOrEmptyId_IsNotFoundOrValidation()
        {
            var harness = new CancelHarness();

            var missing = await harness.Service.CancelOrderAsync(Guid.NewGuid());
            var empty = await harness.Service.CancelOrderAsync(Guid.Empty);

            Assert.Equal(ServiceResponseType.NotFound, missing.ResponseType);
            Assert.Equal(ServiceResponseType.ValidationError, empty.ResponseType);
            Assert.Empty(harness.AuditEntries);
        }

        private sealed class CancelHarness
        {
            private readonly DbContextOptions<AppDbContext> _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase($"admin-order-cancel-{Guid.NewGuid():N}")
                .Options;

            public CancelHarness()
            {
                var audit = new Mock<IAdminAuditService>();
                audit.Setup(service => service.LogAsync(It.IsAny<CreateAdminAuditLogDto>()))
                    .Callback<CreateAdminAuditLogDto>(AuditEntries.Add)
                    .ReturnsAsync(new ServiceResponse<AdminAuditLogDto>(true) { ResponseType = ServiceResponseType.Success });
                Service = new AdminOrderService(
                    new AppDbContext(_options),
                    Mock.Of<IOrderTrackingService>(MockBehavior.Strict),
                    audit.Object,
                    Inventory.Object,
                    Reconciler.Object,
                    new UpdateTrackingRequestValidator(),
                    new UpdateShippingStatusRequestValidator(),
                    new UpdateOrderAdminNoteRequestValidator());
            }

            public Mock<IInventoryReservationService> Inventory { get; } = new(MockBehavior.Strict);

            public Mock<IStripeOrderReconciler> Reconciler { get; } = new(MockBehavior.Strict);

            public List<CreateAdminAuditLogDto> AuditEntries { get; } = [];

            public AdminOrderService Service { get; }

            public async Task<Order> SeedAsync(
                OrderPaymentMethod method,
                OrderStatus orderStatus,
                OrderPaymentStatus paymentStatus = OrderPaymentStatus.Pending,
                FulfillmentStatus fulfillmentStatus = FulfillmentStatus.NotStarted,
                int reservations = 1)
            {
                var order = new Order
                {
                    Id = Guid.NewGuid(),
                    Reference = $"CANCEL-{Guid.NewGuid():N}",
                    UserId = "customer-1",
                    PaymentMethod = method,
                    PaymentStatus = paymentStatus,
                    OrderStatus = orderStatus,
                    FulfillmentStatus = fulfillmentStatus,
                    Currency = "EUR",
                };
                await using var db = new AppDbContext(_options);
                db.Orders.Add(order);
                for (var i = 0; i < reservations; i++)
                {
                    db.InventoryReservations.Add(new InventoryReservation
                    {
                        OrderId = order.Id,
                        ProductId = Guid.NewGuid(),
                        Quantity = 1,
                    });
                }

                await db.SaveChangesAsync();
                return order;
            }

            public Task CancelLocallyAsync(Guid orderId, bool releaseReservations) => UpdateAsync(orderId, order =>
            {
                order.OrderStatus = OrderStatus.Cancelled;
                order.PaymentStatus = OrderPaymentStatus.Cancelled;
            }, releaseReservations);

            public async Task UpdateAsync(Guid orderId, Action<Order> change, bool releaseReservations = false)
            {
                await using var db = new AppDbContext(_options);
                change(await db.Orders.SingleAsync(order => order.Id == orderId));
                if (releaseReservations)
                {
                    foreach (var reservation in db.InventoryReservations.Where(item => item.OrderId == orderId))
                    {
                        reservation.Status = InventoryReservationStatus.Released;
                    }
                }

                await db.SaveChangesAsync();
            }

            public async Task<Order> ReadAsync(Guid orderId)
            {
                await using var db = new AppDbContext(_options);
                return await db.Orders.AsNoTracking().SingleAsync(order => order.Id == orderId);
            }
        }
    }
}
