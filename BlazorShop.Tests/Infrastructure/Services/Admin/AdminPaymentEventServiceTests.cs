namespace BlazorShop.Tests.Infrastructure.Services.Admin
{
    using BlazorShop.Application.DTOs;
    using BlazorShop.Application.DTOs.Admin.Audit;
    using BlazorShop.Application.DTOs.Admin.PaymentEvents;
    using BlazorShop.Application.Services.Contracts.Admin;
    using BlazorShop.Domain.Entities.Payment;
    using BlazorShop.Infrastructure.Data;
    using BlazorShop.Infrastructure.Services.Admin;

    using Microsoft.EntityFrameworkCore;

    using Moq;

    using Xunit;

    // Listing, counting and validation. The atomic resolve itself (ExecuteUpdate) is covered on
    // PostgreSQL in CheckoutIdempotencyPostgreSqlTests.PaymentAttention.
    public sealed class AdminPaymentEventServiceTests
    {
        private static readonly DateTime Received = new(2026, 12, 18, 8, 0, 0, DateTimeKind.Utc);

        private readonly AppDbContext _db = new(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"admin-payment-events-{Guid.NewGuid():N}")
            .Options);

        private readonly Mock<IAdminAuditService> _audit = new(MockBehavior.Strict);

        [Theory]
        [InlineData(null, 2)]
        [InlineData("unresolved", 2)]
        [InlineData(" Unresolved ", 2)]
        [InlineData("resolved", 1)]
        [InlineData("all", 3)]
        public async Task GetAndCount_FilterAttentionEventsByResolution(string? status, int expected)
        {
            await SeedAsync();
            var service = CreateService();

            var page = await service.GetAsync(new AdminPaymentEventQueryDto { Status = status });
            var count = await service.CountAsync(status);

            Assert.True(page.Success, page.Message);
            Assert.Equal(expected, page.Payload!.TotalCount);
            Assert.All(page.Payload.Items, item => Assert.Equal("RequiresAttention", item.Outcome));
            Assert.True(count.Success);
            Assert.Equal(expected, count.Payload!.Count);
            Assert.Equal(status?.Trim().ToLowerInvariant() ?? "unresolved", count.Payload.Status);
        }

        [Fact]
        public async Task Get_ListsNewestFirst_WithOrderAndAmountWhenLinked()
        {
            var seeded = await SeedAsync();
            var service = CreateService();

            var page = await service.GetAsync(new AdminPaymentEventQueryDto { Status = "unresolved" });

            var items = page.Payload!.Items.ToList();
            Assert.Equal([seeded.NewestUnresolved, seeded.OlderUnresolved], items.Select(item => item.Id));
            var linked = items.Single(item => item.Id == seeded.OlderUnresolved);
            Assert.Equal("ORDER-ATTENTION", linked.OrderReference);
            Assert.Equal(2500, linked.ExpectedAmountMinor);
            Assert.Equal("EUR", linked.Currency);
            var unlinked = items.Single(item => item.Id == seeded.NewestUnresolved);
            Assert.Null(unlinked.OrderId);
            Assert.Null(unlinked.OrderReference);
        }

        [Fact]
        public async Task Get_ClampsThePageSize()
        {
            var service = CreateService();

            var page = await service.GetAsync(new AdminPaymentEventQueryDto { PageSize = 1000, Page = 0 });

            Assert.Equal(100, page.Payload!.PageSize);
            Assert.Equal(1, page.Payload.PageNumber);
        }

        [Fact]
        public async Task UnknownStatus_IsAValidationError()
        {
            var service = CreateService();

            var page = await service.GetAsync(new AdminPaymentEventQueryDto { Status = "pending" });
            var count = await service.CountAsync("pending");

            Assert.Equal(ServiceResponseType.ValidationError, page.ResponseType);
            Assert.Equal(ServiceResponseType.ValidationError, count.ResponseType);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public async Task Resolve_RequiresANote(string? note)
        {
            var seeded = await SeedAsync();

            var result = await CreateService().ResolveAsync(
                seeded.OlderUnresolved,
                new ResolvePaymentEventRequest { ResolutionNote = note },
                "admin-1");

            Assert.Equal(ServiceResponseType.ValidationError, result.ResponseType);
            Assert.Null((await _db.PaymentProviderEvents.AsNoTracking().SingleAsync(item => item.Id == seeded.OlderUnresolved)).ResolvedOn);
            _audit.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task Resolve_RejectsANoteOver2000Characters()
        {
            var seeded = await SeedAsync();

            var result = await CreateService().ResolveAsync(
                seeded.OlderUnresolved,
                new ResolvePaymentEventRequest { ResolutionNote = new string('x', 2001) },
                "admin-1");

            Assert.Equal(ServiceResponseType.ValidationError, result.ResponseType);
            _audit.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task Resolve_UnknownEvent_IsNotFound()
        {
            var result = await CreateService().ResolveAsync(
                Guid.NewGuid(),
                new ResolvePaymentEventRequest { ResolutionNote = "Checked." },
                "admin-1");

            Assert.Equal(ServiceResponseType.NotFound, result.ResponseType);
            _audit.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task Resolve_EventThatDoesNotRequireAttention_IsAConflict()
        {
            var seeded = await SeedAsync();

            var result = await CreateService().ResolveAsync(
                seeded.Rejected,
                new ResolvePaymentEventRequest { ResolutionNote = "Checked." },
                "admin-1");

            Assert.Equal(ServiceResponseType.Conflict, result.ResponseType);
            _audit.VerifyNoOtherCalls();
        }

        private AdminPaymentEventService CreateService() => new(_db, _audit.Object);

        private async Task<Seeded> SeedAsync()
        {
            var order = new Order
            {
                Id = Guid.NewGuid(),
                UserId = "customer-1",
                Reference = "ORDER-ATTENTION",
                Currency = "EUR",
                PaymentMethod = OrderPaymentMethod.Stripe,
            };
            var transaction = new PaymentTransaction
            {
                Id = Guid.NewGuid(),
                OrderId = order.Id,
                Provider = PaymentProviderNames.Stripe,
                ExpectedAmountMinor = 2500,
                Currency = "EUR",
            };
            var olderUnresolved = Event(PaymentProviderEventOutcome.RequiresAttention, Received, order.Id, transaction.Id);
            var newestUnresolved = Event(PaymentProviderEventOutcome.RequiresAttention, Received.AddMinutes(5));
            var resolved = Event(PaymentProviderEventOutcome.RequiresAttention, Received.AddMinutes(1));
            resolved.ResolvedOn = Received.AddHours(1);
            resolved.ResolutionNote = "Refunded.";
            var rejected = Event(PaymentProviderEventOutcome.Rejected, Received.AddMinutes(2));
            _db.AddRange(order, transaction, olderUnresolved, newestUnresolved, resolved, rejected);
            await _db.SaveChangesAsync();
            _db.ChangeTracker.Clear();
            return new Seeded(olderUnresolved.Id, newestUnresolved.Id, rejected.Id);
        }

        private static PaymentProviderEvent Event(
            PaymentProviderEventOutcome outcome,
            DateTime receivedOn,
            Guid? orderId = null,
            Guid? transactionId = null) => new()
            {
                Provider = PaymentProviderNames.Stripe,
                ProviderEventId = $"evt_{Guid.NewGuid():N}",
                EventType = "checkout.session.completed",
                OrderId = orderId,
                PaymentTransactionId = transactionId,
                ProcessingOutcome = outcome,
                ReceivedOn = receivedOn,
                FailureReason = "Illegal payment transition Cancelled -> Paid.",
            };

        private sealed record Seeded(Guid OlderUnresolved, Guid NewestUnresolved, Guid Rejected);
    }
}
