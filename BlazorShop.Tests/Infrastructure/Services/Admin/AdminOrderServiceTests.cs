namespace BlazorShop.Tests.Infrastructure.Services.Admin
{
    using BlazorShop.Application.DTOs;
    using BlazorShop.Application.DTOs.Admin.Audit;
    using BlazorShop.Application.DTOs.Admin.Orders;
    using BlazorShop.Application.DTOs.Payment;
    using BlazorShop.Application.Services.Contracts.Admin;
    using BlazorShop.Application.Services.Contracts.Payment;
    using BlazorShop.Application.Validations.Orders;
    using BlazorShop.Domain.Contracts.Payment;
    using BlazorShop.Domain.Entities;
    using BlazorShop.Domain.Entities.Payment;
    using BlazorShop.Infrastructure.Data;
    using BlazorShop.Infrastructure.Services.Admin;

    using Microsoft.EntityFrameworkCore;

    using Moq;

    using Xunit;

    public partial class AdminOrderServiceTests
    {
        [Fact]
        public async Task UpdateShippingStatusAsync_RejectsInvalidStatus()
        {
            await using var context = CreateContext();
            var service = CreateService(context);

            var result = await service.UpdateShippingStatusAsync(Guid.NewGuid(), new UpdateShippingStatusRequest { FulfillmentStatus = "Lost" });

            Assert.False(result.Success);
            Assert.Equal(ServiceResponseType.ValidationError, result.ResponseType);
        }

        [Theory]
        [InlineData("1")]
        [InlineData("OutForDeliveryOutForDeliveryX")]
        [InlineData("")]
        public async Task UpdateShippingStatusAsync_RejectsNumericOverlongOrMissingStatus_WithoutCallingTracking(string status)
        {
            await using var context = CreateContext();
            var tracking = new Mock<IOrderTrackingService>(MockBehavior.Strict);
            var service = CreateService(context, tracking.Object);

            var result = await service.UpdateShippingStatusAsync(Guid.NewGuid(), new UpdateShippingStatusRequest { FulfillmentStatus = status });

            Assert.False(result.Success);
            Assert.Equal(ServiceResponseType.ValidationError, result.ResponseType);
            Assert.Equal("Fulfillment status is invalid.", result.Message);
        }

        [Theory]
        [InlineData("javascript:alert(1)")]
        [InlineData("data:text/html,<script>alert(1)</script>")]
        [InlineData("vbscript:msgbox(1)")]
        [InlineData("//evil.test")]
        [InlineData("not a url")]
        public async Task UpdateTrackingAsync_RejectsUnsafeUrl_WithoutCallingTrackingOrAudit(string url)
        {
            await using var context = CreateContext();
            var tracking = new Mock<IOrderTrackingService>(MockBehavior.Strict);
            var audit = CreateAudit();
            var service = CreateService(context, tracking.Object, audit.Object);

            var result = await service.UpdateTrackingAsync(Guid.NewGuid(), new UpdateTrackingRequest { Carrier = "UPS", TrackingNumber = "1Z", TrackingUrl = url });

            Assert.False(result.Success);
            Assert.Equal(ServiceResponseType.ValidationError, result.ResponseType);
            Assert.Equal("Tracking URL must be an absolute http or https URL.", result.Message);
            audit.Verify(item => item.LogAsync(It.IsAny<CreateAdminAuditLogDto>()), Times.Never);
        }

        [Fact]
        public async Task UpdateTrackingAsync_PassesTrimmedValuesToTheTrackingService()
        {
            await using var context = CreateContext();
            var order = new Order { Id = Guid.NewGuid(), Reference = "BS-T", UserId = "user-1" };
            context.Orders.Add(order);
            await context.SaveChangesAsync();
            var tracking = new Mock<IOrderTrackingService>(MockBehavior.Strict);
            tracking.Setup(item => item.UpdateTrackingDetailsAsync(order.Id, "UPS", "1Z", "https://carrier.test/t", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new OrderTrackingTransitionResult(OrderTrackingTransitionOutcome.Applied));
            var service = CreateService(context, tracking.Object);

            var result = await service.UpdateTrackingAsync(order.Id, new UpdateTrackingRequest
            {
                Carrier = "  UPS ",
                TrackingNumber = " 1Z ",
                TrackingUrl = "  https://carrier.test/t  ",
            });

            Assert.True(result.Success, result.Message);
            tracking.VerifyAll();
        }

        [Fact]
        public async Task UpdateAdminNoteAsync_RejectsNoteOverTheColumnLength_AndTrimsBeforeMeasuring()
        {
            await using var context = CreateContext();
            var order = new Order { Id = Guid.NewGuid(), Reference = "BS-N", UserId = "user-1" };
            context.Orders.Add(order);
            await context.SaveChangesAsync();
            var service = CreateService(context);

            var tooLong = await service.UpdateAdminNoteAsync(order.Id, new UpdateOrderAdminNoteRequest { AdminNote = new string('n', 2001) });
            var padded = await service.UpdateAdminNoteAsync(order.Id, new UpdateOrderAdminNoteRequest { AdminNote = "  " + new string('n', 2000) + "  " });

            Assert.Equal(ServiceResponseType.ValidationError, tooLong.ResponseType);
            Assert.Equal("Admin note must be 2,000 characters or fewer.", tooLong.Message);
            Assert.True(padded.Success, padded.Message);
            Assert.Equal(2000, (await context.Orders.AsNoTracking().SingleAsync()).AdminNote!.Length);
        }

        [Fact]
        public async Task UpdateAdminNoteAsync_SavesNote()
        {
            await using var context = CreateContext();
            var order = new Order { Id = Guid.NewGuid(), Reference = "BS-1", UserId = "user-1" };
            context.Orders.Add(order);
            await context.SaveChangesAsync();
            var service = CreateService(context);

            var result = await service.UpdateAdminNoteAsync(order.Id, new UpdateOrderAdminNoteRequest { AdminNote = "Call before shipping" });

            Assert.True(result.Success);
            Assert.Equal("Call before shipping", (await context.Orders.FindAsync(order.Id))!.AdminNote);
        }

        [Fact]
        public async Task GetByIdAsync_UsesPurchaseSnapshotsAfterCatalogMutationAndRemoval()
        {
            await using var context = CreateContext();
            var category = new Category { Id = Guid.NewGuid(), Name = "Shoes" };
            var product = new Product
            {
                Id = Guid.NewGuid(),
                Name = "Original Runner",
                Price = 80m,
                CategoryId = category.Id,
            };
            var variant = new ProductVariant
            {
                Id = Guid.NewGuid(),
                ProductId = product.Id,
                Sku = "ORIGINAL-SKU",
                SizeScale = SizeScale.ShoesUS,
                SizeValue = "10",
                Color = "Black",
                Price = 95m,
                Stock = 3,
            };
            var order = new Order
            {
                Id = Guid.NewGuid(),
                Reference = "BS-2",
                UserId = string.Empty,
                Lines =
                [
                    new OrderLine
                    {
                        ProductId = product.Id,
                        ProductVariantId = variant.Id,
                        ProductNameSnapshot = "Original Runner",
                        SkuSnapshot = "ORIGINAL-SKU",
                        SizeScaleSnapshot = "ShoesUS",
                        SizeValueSnapshot = "10",
                        ColorSnapshot = "Black",
                        Quantity = 1,
                        UnitPrice = 95m,
                        LineTotal = 95m,
                    },
                ],
            };
            context.AddRange(category, product, variant, order);
            await context.SaveChangesAsync();
            var service = CreateService(context);

            product.Name = "Renamed Runner";
            product.Price = 1m;
            variant.Sku = "CHANGED-SKU";
            variant.SizeScale = SizeScale.ShoesUK;
            variant.SizeValue = "10";
            variant.Color = "White";
            variant.Price = 1m;
            await context.SaveChangesAsync();

            var resultAfterMutation = await service.GetByIdAsync(order.Id);

            AssertSnapshot(resultAfterMutation, variant.Id);

            context.ProductVariants.Remove(variant);
            context.Products.Remove(product);
            await context.SaveChangesAsync();

            var resultAfterRemoval = await service.GetByIdAsync(order.Id);

            AssertSnapshot(resultAfterRemoval, variant.Id);
        }

        [Fact]
        public async Task GetByIdAsync_ReturnsTheShippingAddressSnapshot_AndNullForLegacyOrders()
        {
            await using var context = CreateContext();
            var address = BlazorShop.Testing.TestShippingAddress.Create();
            var current = new Order { Id = Guid.NewGuid(), Reference = "CURRENT", UserId = "user-1" };
            BlazorShop.Application.Services.Payment.OrderShippingAddress.Apply(current, address);
            var legacy = new Order { Id = Guid.NewGuid(), Reference = "LEGACY", UserId = "user-1" };
            context.AddRange(current, legacy);
            await context.SaveChangesAsync();
            var service = CreateService(context);

            Assert.Equal(address, (await service.GetByIdAsync(current.Id)).Payload!.ShippingAddressDetails);
            Assert.Null((await service.GetByIdAsync(legacy.Id)).Payload!.ShippingAddressDetails);
        }

        private static void AssertSnapshot(ServiceResponse<GetOrder> result, Guid variantId)
        {
            Assert.True(result.Success);
            var line = Assert.Single(result.Payload!.Lines);
            Assert.Equal(variantId, line.VariantId);
            Assert.Equal("Original Runner", line.ProductName);
            Assert.Equal("ORIGINAL-SKU", line.Sku);
            Assert.Equal("ShoesUS", line.SizeScale);
            Assert.Equal("10", line.SizeValue);
            Assert.Equal("Black", line.Color);
            Assert.Equal(95m, line.UnitPrice);
            Assert.Equal(95m, line.LineTotal);
        }

        [Theory]
        [InlineData("tracking", OrderTrackingTransitionOutcome.Applied, "Order.TrackingUpdated")]
        [InlineData("shipping-status", OrderTrackingTransitionOutcome.Applied, "Order.FulfillmentStatusUpdated")]
        [InlineData("tracking", OrderTrackingTransitionOutcome.AlreadyApplied, null)]
        [InlineData("shipping-status", OrderTrackingTransitionOutcome.AlreadyApplied, null)]
        public async Task FulfillmentUpdates_AuditOnlyAnAppliedChange(string action, OrderTrackingTransitionOutcome outcome, string? expectedAudit)
        {
            await using var context = CreateContext();
            var order = new Order { Id = Guid.NewGuid(), Reference = "BS-AUDIT", UserId = "user-1" };
            context.Orders.Add(order);
            await context.SaveChangesAsync();
            var audit = CreateAudit();
            var service = CreateService(context, audit, outcome);

            var result = await RunFulfillmentUpdateAsync(service, action, order.Id);

            Assert.True(result.Success, result.Message);
            if (expectedAudit is null)
            {
                audit.Verify(item => item.LogAsync(It.IsAny<CreateAdminAuditLogDto>()), Times.Never);
            }
            else
            {
                audit.Verify(item => item.LogAsync(It.Is<CreateAdminAuditLogDto>(entry =>
                    entry.Action == expectedAudit && entry.EntityType == "Order" && entry.EntityId == order.Id.ToString())), Times.Once);
            }
        }

        [Theory]
        [InlineData("tracking", OrderTrackingTransitionOutcome.NotFound, ServiceResponseType.NotFound)]
        [InlineData("tracking", OrderTrackingTransitionOutcome.ValidationError, ServiceResponseType.ValidationError)]
        [InlineData("tracking", OrderTrackingTransitionOutcome.Conflict, ServiceResponseType.Conflict)]
        [InlineData("shipping-status", OrderTrackingTransitionOutcome.NotFound, ServiceResponseType.NotFound)]
        [InlineData("shipping-status", OrderTrackingTransitionOutcome.ValidationError, ServiceResponseType.ValidationError)]
        [InlineData("shipping-status", OrderTrackingTransitionOutcome.Conflict, ServiceResponseType.Conflict)]
        public async Task FulfillmentUpdates_MapLifecycleFailures_WithoutAudit(
            string action,
            OrderTrackingTransitionOutcome outcome,
            ServiceResponseType expected)
        {
            await using var context = CreateContext();
            var audit = CreateAudit();
            var service = CreateService(context, audit, outcome);

            var result = await RunFulfillmentUpdateAsync(service, action, Guid.NewGuid());

            Assert.False(result.Success);
            Assert.Equal(expected, result.ResponseType);
            audit.Verify(item => item.LogAsync(It.IsAny<CreateAdminAuditLogDto>()), Times.Never);
        }

        private static Task<ServiceResponse<GetOrder>> RunFulfillmentUpdateAsync(AdminOrderService service, string action, Guid orderId)
        {
            return action == "tracking"
                ? service.UpdateTrackingAsync(orderId, new UpdateTrackingRequest { Carrier = "UPS", TrackingNumber = "1Z123", TrackingUrl = "https://example.com/track" })
                : service.UpdateShippingStatusAsync(orderId, new UpdateShippingStatusRequest { FulfillmentStatus = "Shipped" });
        }

        private static Mock<IAdminAuditService> CreateAudit()
        {
            var audit = new Mock<IAdminAuditService>();
            audit.Setup(service => service.LogAsync(It.IsAny<CreateAdminAuditLogDto>()))
                .ReturnsAsync(new ServiceResponse<AdminAuditLogDto>(true)
                {
                    Payload = new AdminAuditLogDto { Id = Guid.NewGuid() },
                    ResponseType = ServiceResponseType.Success,
                });
            return audit;
        }

        private static AdminOrderService CreateService(AppDbContext context)
        {
            return CreateService(context, CreateAudit(), OrderTrackingTransitionOutcome.Applied);
        }

        private static AdminOrderService CreateService(
            AppDbContext context,
            Mock<IAdminAuditService> audit,
            OrderTrackingTransitionOutcome trackingOutcome)
        {
            var tracking = new Mock<IOrderTrackingService>();
            tracking.Setup(service => service.UpdateTrackingDetailsAsync(
                    It.IsAny<Guid>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new OrderTrackingTransitionResult(trackingOutcome, "Lifecycle failure"));
            tracking.Setup(service => service.TransitionFulfillmentAsync(
                    It.IsAny<Guid>(),
                    It.IsAny<string>(),
                    It.IsAny<DateTime?>(),
                    It.IsAny<DateTime?>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new OrderTrackingTransitionResult(trackingOutcome, "Lifecycle failure"));

            return new AdminOrderService(
                context,
                tracking.Object,
                audit.Object,
                Mock.Of<IInventoryReservationService>(MockBehavior.Strict),
                Mock.Of<IStripeOrderReconciler>(MockBehavior.Strict),
                new UpdateTrackingRequestValidator(),
                new UpdateShippingStatusRequestValidator(),
                new UpdateOrderAdminNoteRequestValidator());
        }

        private static AdminOrderService CreateService(AppDbContext context, IOrderTrackingService tracking, IAdminAuditService? audit = null)
        {
            return new AdminOrderService(
                context,
                tracking,
                audit ?? CreateAudit().Object,
                Mock.Of<IInventoryReservationService>(MockBehavior.Strict),
                Mock.Of<IStripeOrderReconciler>(MockBehavior.Strict),
                new UpdateTrackingRequestValidator(),
                new UpdateShippingStatusRequestValidator(),
                new UpdateOrderAdminNoteRequestValidator());
        }

        private static AppDbContext CreateContext()
        {
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase($"admin-orders-{Guid.NewGuid()}")
                .Options;

            return new AppDbContext(options);
        }
    }
}
