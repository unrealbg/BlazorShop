namespace BlazorShop.Tests.Infrastructure.Services
{
    using BlazorShop.Domain.Contracts;
    using BlazorShop.Domain.Contracts.Payment;
    using BlazorShop.Domain.Entities.Payment;
    using BlazorShop.Infrastructure.Data;
    using BlazorShop.Infrastructure.Services;

    using Microsoft.EntityFrameworkCore;

    using Moq;

    using Xunit;

    public class OrderTrackingServiceTests
    {
        [Fact]
        public async Task UpdateTrackingAsync_ReturnsFalse_WhenOrderDoesNotExist()
        {
            await using var context = CreateContext();
            var emailService = new Mock<IEmailService>();
            var service = new OrderTrackingService(context, emailService.Object);

            var result = await service.UpdateTrackingAsync(Guid.NewGuid(), "UPS", "1Z123", "https://example.com/track");

            Assert.False(result);
            emailService.Verify(email => email.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task UpdateShippingStatusAsync_ReturnsTrue_WhenOrderExists()
        {
            await using var context = CreateContext();
            var order = new Order
            {
                Id = Guid.NewGuid(),
                UserId = "user-1",
                Reference = "order-1",
                OrderStatus = OrderStatus.Confirmed,
                PaymentStatus = OrderPaymentStatus.Paid,
                PaymentMethod = OrderPaymentMethod.Stripe,
                FulfillmentStatus = FulfillmentStatus.NotStarted,
            };

            context.Orders.Add(order);
            await context.SaveChangesAsync();

            var emailService = new Mock<IEmailService>();
            var service = new OrderTrackingService(context, emailService.Object);
            var shippedOn = new DateTime(2026, 4, 20, 0, 0, 0, DateTimeKind.Utc);

            var result = await service.UpdateShippingStatusAsync(order.Id, "Shipped", shippedOn);

            Assert.True(result);

            var savedOrder = await context.Orders.SingleAsync(saved => saved.Id == order.Id);
            Assert.Equal(FulfillmentStatus.Shipped, savedOrder.FulfillmentStatus);
            Assert.Equal(OrderPaymentStatus.Paid, savedOrder.PaymentStatus);
            Assert.Equal(shippedOn, savedOrder.ShippedOn);
            Assert.NotNull(savedOrder.LastTrackingUpdate);
        }

        [Theory]
        [InlineData(OrderPaymentMethod.Stripe)]
        [InlineData(OrderPaymentMethod.BankTransfer)]
        public async Task UnpaidElectronicOrder_CannotBeFulfilled(OrderPaymentMethod paymentMethod)
        {
            await using var context = CreateContext();
            var order = new Order
            {
                Id = Guid.NewGuid(),
                Reference = "unpaid",
                OrderStatus = OrderStatus.Confirmed,
                PaymentStatus = OrderPaymentStatus.Pending,
                PaymentMethod = paymentMethod,
            };
            context.Orders.Add(order);
            await context.SaveChangesAsync();
            var service = new OrderTrackingService(context, Mock.Of<IEmailService>());

            var result = await service.TransitionFulfillmentAsync(order.Id, "Shipped");

            Assert.Equal(OrderTrackingTransitionOutcome.Conflict, result.Outcome);
            Assert.Equal(FulfillmentStatus.NotStarted, order.FulfillmentStatus);
            Assert.Equal(OrderPaymentStatus.Pending, order.PaymentStatus);
        }

        [Fact]
        public async Task CashOnDeliveryDelivery_DoesNotImplyPayment_AndRepeatPreservesTimestamps()
        {
            await using var context = CreateContext();
            var order = new Order
            {
                Id = Guid.NewGuid(),
                Reference = "cod",
                OrderStatus = OrderStatus.Confirmed,
                PaymentStatus = OrderPaymentStatus.Pending,
                PaymentMethod = OrderPaymentMethod.CashOnDelivery,
            };
            context.Orders.Add(order);
            await context.SaveChangesAsync();
            var service = new OrderTrackingService(context, Mock.Of<IEmailService>());
            var shippedOn = new DateTime(2026, 8, 1, 10, 0, 0, DateTimeKind.Utc);
            var deliveredOn = shippedOn.AddDays(2);

            Assert.Equal(OrderTrackingTransitionOutcome.Applied,
                (await service.TransitionFulfillmentAsync(order.Id, "Shipped", shippedOn)).Outcome);
            Assert.Equal(OrderTrackingTransitionOutcome.Applied,
                (await service.TransitionFulfillmentAsync(order.Id, "InTransit")).Outcome);
            Assert.Equal(OrderTrackingTransitionOutcome.Applied,
                (await service.TransitionFulfillmentAsync(order.Id, "Delivered", deliveredOn: deliveredOn)).Outcome);
            var lastUpdate = order.LastTrackingUpdate;

            var repeated = await service.TransitionFulfillmentAsync(
                order.Id,
                "Delivered",
                deliveredOn: deliveredOn.AddDays(1));

            Assert.Equal(OrderTrackingTransitionOutcome.AlreadyApplied, repeated.Outcome);
            Assert.Equal(deliveredOn, order.DeliveredOn);
            Assert.Equal(lastUpdate, order.LastTrackingUpdate);
            Assert.Equal(OrderPaymentStatus.Pending, order.PaymentStatus);
            Assert.Equal(OrderStatus.Confirmed, order.OrderStatus);
        }

        [Fact]
        public async Task BackwardFulfillmentTransition_IsRejected()
        {
            await using var context = CreateContext();
            var order = new Order
            {
                Id = Guid.NewGuid(),
                Reference = "backward",
                OrderStatus = OrderStatus.Confirmed,
                PaymentStatus = OrderPaymentStatus.Paid,
                PaymentMethod = OrderPaymentMethod.Stripe,
                FulfillmentStatus = FulfillmentStatus.InTransit,
                ShippedOn = DateTime.UtcNow.AddDays(-1),
            };
            context.Orders.Add(order);
            await context.SaveChangesAsync();
            var service = new OrderTrackingService(context, Mock.Of<IEmailService>());

            var result = await service.TransitionFulfillmentAsync(order.Id, "Shipped");

            Assert.Equal(OrderTrackingTransitionOutcome.Conflict, result.Outcome);
            Assert.Equal(FulfillmentStatus.InTransit, order.FulfillmentStatus);
            Assert.Equal(OrderPaymentStatus.Paid, order.PaymentStatus);
        }

        [Theory]
        [InlineData("UnknownStatus")]
        [InlineData("999")]
        public async Task UndefinedFulfillmentStatus_IsAValidationError(string target)
        {
            await using var context = CreateContext();
            var service = new OrderTrackingService(context, Mock.Of<IEmailService>());

            var result = await service.TransitionFulfillmentAsync(Guid.NewGuid(), target);

            Assert.Equal(OrderTrackingTransitionOutcome.ValidationError, result.Outcome);
        }

        [Fact]
        public async Task FutureFulfillmentTimestamp_IsAValidationError()
        {
            await using var context = CreateContext();
            var service = new OrderTrackingService(context, Mock.Of<IEmailService>());

            var result = await service.TransitionFulfillmentAsync(
                Guid.NewGuid(),
                "Shipped",
                DateTime.UtcNow.AddMinutes(10));

            Assert.Equal(OrderTrackingTransitionOutcome.ValidationError, result.Outcome);
        }

        [Fact]
        public async Task DeliveredBeforeOriginalShippedTimestamp_IsAValidationError()
        {
            await using var context = CreateContext();
            var shippedOn = DateTime.UtcNow.AddDays(-1);
            var order = new Order
            {
                Id = Guid.NewGuid(),
                Reference = "invalid-delivery-time",
                OrderStatus = OrderStatus.Confirmed,
                PaymentStatus = OrderPaymentStatus.Paid,
                PaymentMethod = OrderPaymentMethod.Stripe,
                FulfillmentStatus = FulfillmentStatus.InTransit,
                ShippedOn = shippedOn,
            };
            context.Orders.Add(order);
            await context.SaveChangesAsync();
            var service = new OrderTrackingService(context, Mock.Of<IEmailService>());

            var result = await service.TransitionFulfillmentAsync(
                order.Id,
                "Delivered",
                deliveredOn: shippedOn.AddMinutes(-1));

            Assert.Equal(OrderTrackingTransitionOutcome.ValidationError, result.Outcome);
            Assert.Equal(FulfillmentStatus.InTransit, order.FulfillmentStatus);
        }

        [Theory]
        [InlineData(OrderStatus.Cancelled)]
        [InlineData(OrderStatus.Completed)]
        public async Task TerminalOrder_CannotBeFulfilled(OrderStatus orderStatus)
        {
            await using var context = CreateContext();
            var order = new Order
            {
                Id = Guid.NewGuid(),
                Reference = "terminal-order",
                OrderStatus = orderStatus,
                PaymentStatus = OrderPaymentStatus.Paid,
                PaymentMethod = OrderPaymentMethod.Stripe,
            };
            context.Orders.Add(order);
            await context.SaveChangesAsync();
            var service = new OrderTrackingService(context, Mock.Of<IEmailService>());

            var result = await service.TransitionFulfillmentAsync(order.Id, "Shipped");

            Assert.Equal(OrderTrackingTransitionOutcome.Conflict, result.Outcome);
            Assert.Equal(FulfillmentStatus.NotStarted, order.FulfillmentStatus);
        }

        [Fact]
        public async Task UnresolvedPaymentAttention_BlocksFulfillmentAndTracking_UntilResolved()
        {
            await using var context = CreateContext();
            var order = PaidStripeOrder();
            var attention = AttentionEvent(order.Id, PaymentProviderEventOutcome.RequiresAttention);
            context.AddRange(order, attention);
            await context.SaveChangesAsync();
            var service = new OrderTrackingService(context, Mock.Of<IEmailService>());

            var blockedShipping = await service.TransitionFulfillmentAsync(order.Id, "Shipped");
            var blockedTracking = await service.UpdateTrackingDetailsAsync(order.Id, "UPS", "1Z", "https://example.com/t");

            Assert.Equal(OrderTrackingTransitionOutcome.Conflict, blockedShipping.Outcome);
            Assert.Equal(OrderTrackingService.UnresolvedPaymentAttentionMessage, blockedShipping.ErrorMessage);
            Assert.Equal(OrderTrackingTransitionOutcome.Conflict, blockedTracking.Outcome);
            Assert.Equal(FulfillmentStatus.NotStarted, (await context.Orders.AsNoTracking().SingleAsync()).FulfillmentStatus);

            attention.ResolvedOn = DateTime.UtcNow;
            attention.ResolutionNote = "Refunded in Stripe.";
            await context.SaveChangesAsync();

            var allowed = await service.TransitionFulfillmentAsync(order.Id, "Shipped");

            Assert.Equal(OrderTrackingTransitionOutcome.Applied, allowed.Outcome);
            Assert.Equal(FulfillmentStatus.Shipped, (await context.Orders.AsNoTracking().SingleAsync()).FulfillmentStatus);
        }

        [Theory]
        [InlineData(PaymentProviderEventOutcome.Rejected)]
        [InlineData(PaymentProviderEventOutcome.Processed)]
        [InlineData(PaymentProviderEventOutcome.Ignored)]
        public async Task OtherPaymentEvents_DoNotBlockFulfillment(PaymentProviderEventOutcome outcome)
        {
            await using var context = CreateContext();
            var order = PaidStripeOrder();
            context.AddRange(order, AttentionEvent(order.Id, outcome));
            await context.SaveChangesAsync();
            var service = new OrderTrackingService(context, Mock.Of<IEmailService>());

            var result = await service.TransitionFulfillmentAsync(order.Id, "Shipped");

            Assert.Equal(OrderTrackingTransitionOutcome.Applied, result.Outcome);
        }

        [Fact]
        public async Task AttentionOnAnotherOrder_DoesNotBlockThisOrder()
        {
            await using var context = CreateContext();
            var order = PaidStripeOrder();
            context.AddRange(order, AttentionEvent(Guid.NewGuid(), PaymentProviderEventOutcome.RequiresAttention));
            await context.SaveChangesAsync();
            var service = new OrderTrackingService(context, Mock.Of<IEmailService>());

            var result = await service.TransitionFulfillmentAsync(order.Id, "Shipped");

            Assert.Equal(OrderTrackingTransitionOutcome.Applied, result.Outcome);
        }

        [Theory]
        [InlineData("https://carrier.test/track?id=1Z&lang=en")]
        [InlineData("http://carrier.test/track/1Z")]
        public async Task UpdateTrackingDetailsAsync_StoresHttpAndHttpsUrls_AndEncodesTheEmail(string url)
        {
            await using var context = CreateContext();
            var order = PaidStripeOrder();
            order.CustomerEmailSnapshot = "customer@example.test";
            context.Add(order);
            await context.SaveChangesAsync();
            var email = new Mock<IEmailService>();
            string? body = null;
            email.Setup(item => item.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Callback<string, string, string>((_, _, sent) => body = sent)
                .Returns(Task.CompletedTask);
            var service = new OrderTrackingService(context, email.Object);

            var result = await service.UpdateTrackingDetailsAsync(order.Id, "<b>UPS</b>", "1Z\"><script>", url);

            Assert.Equal(OrderTrackingTransitionOutcome.Applied, result.Outcome);
            Assert.Equal(url, (await context.Orders.AsNoTracking().SingleAsync()).TrackingUrl);
            Assert.NotNull(body);
            Assert.Contains("&lt;b&gt;UPS&lt;/b&gt;", body, StringComparison.Ordinal);
            Assert.Contains("1Z&quot;&gt;&lt;script&gt;", body, StringComparison.Ordinal);
            Assert.DoesNotContain("<script>", body, StringComparison.Ordinal);
            Assert.Contains($"href=\"{System.Net.WebUtility.HtmlEncode(url)}\"", body, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("javascript:alert(1)")]
        [InlineData("data:text/html,<script>alert(1)</script>")]
        [InlineData("vbscript:msgbox(1)")]
        [InlineData("//evil.test/track")]
        [InlineData("not a url")]
        [InlineData("https://")]
        public async Task UpdateTrackingDetailsAsync_RejectsUnsafeUrls_WithoutSavingOrEmailing(string url)
        {
            await using var context = CreateContext();
            var order = PaidStripeOrder();
            order.CustomerEmailSnapshot = "customer@example.test";
            context.Add(order);
            await context.SaveChangesAsync();
            var email = new Mock<IEmailService>();
            var service = new OrderTrackingService(context, email.Object);

            var result = await service.UpdateTrackingDetailsAsync(order.Id, "UPS", "1Z", url);

            Assert.Equal(OrderTrackingTransitionOutcome.ValidationError, result.Outcome);
            Assert.Equal("Tracking URL must be an absolute http or https URL.", result.ErrorMessage);
            var stored = await context.Orders.AsNoTracking().SingleAsync();
            Assert.Null(stored.TrackingUrl);
            Assert.Null(stored.ShippingCarrier);
            Assert.Null(stored.LastTrackingUpdate);
            email.Verify(item => item.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task UpdateTrackingDetailsAsync_RejectsOverlongUrlCarrierAndTrackingNumber()
        {
            await using var context = CreateContext();
            var order = PaidStripeOrder();
            context.Add(order);
            await context.SaveChangesAsync();
            var service = new OrderTrackingService(context, Mock.Of<IEmailService>());

            var longUrl = await service.UpdateTrackingDetailsAsync(order.Id, "UPS", "1Z", "https://carrier.test/" + new string('a', 2048));
            var longCarrier = await service.UpdateTrackingDetailsAsync(order.Id, new string('c', 129), "1Z", "https://carrier.test/t");
            var longNumber = await service.UpdateTrackingDetailsAsync(order.Id, "UPS", new string('n', 129), "https://carrier.test/t");

            Assert.Equal(OrderTrackingTransitionOutcome.ValidationError, longUrl.Outcome);
            Assert.Equal(OrderTrackingTransitionOutcome.ValidationError, longCarrier.Outcome);
            Assert.Equal(OrderTrackingTransitionOutcome.ValidationError, longNumber.Outcome);
            Assert.Null((await context.Orders.AsNoTracking().SingleAsync()).LastTrackingUpdate);
        }

        [Fact]
        public async Task UpdateTrackingDetailsAsync_AllowsClearingTheUrl()
        {
            await using var context = CreateContext();
            var order = PaidStripeOrder();
            order.TrackingUrl = "https://carrier.test/old";
            context.Add(order);
            await context.SaveChangesAsync();
            var service = new OrderTrackingService(context, Mock.Of<IEmailService>());

            var result = await service.UpdateTrackingDetailsAsync(order.Id, "UPS", "1Z", string.Empty);

            Assert.Equal(OrderTrackingTransitionOutcome.Applied, result.Outcome);
            Assert.Equal(string.Empty, (await context.Orders.AsNoTracking().SingleAsync()).TrackingUrl);
        }

        private static Order PaidStripeOrder() => new()
        {
            Id = Guid.NewGuid(),
            UserId = "user-1",
            Reference = $"attention-{Guid.NewGuid():N}",
            OrderStatus = OrderStatus.Confirmed,
            PaymentStatus = OrderPaymentStatus.Paid,
            PaymentMethod = OrderPaymentMethod.Stripe,
            FulfillmentStatus = FulfillmentStatus.NotStarted,
        };

        private static PaymentProviderEvent AttentionEvent(Guid orderId, PaymentProviderEventOutcome outcome) => new()
        {
            Provider = PaymentProviderNames.Stripe,
            ProviderEventId = $"evt_{Guid.NewGuid():N}",
            EventType = "checkout.session.async_payment_failed",
            OrderId = orderId,
            ProcessingOutcome = outcome,
        };

        private static AppDbContext CreateContext()
        {
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase($"order-tracking-service-tests-{Guid.NewGuid()}")
                .Options;

            return new AppDbContext(options);
        }
    }
}
