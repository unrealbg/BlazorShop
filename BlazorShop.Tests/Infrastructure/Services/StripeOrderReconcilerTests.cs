namespace BlazorShop.Tests.Infrastructure.Services
{
    using System.Text.Json;

    using BlazorShop.Application.DTOs.Payment;
    using BlazorShop.Application.Options;
    using BlazorShop.Application.Services.Contracts.Payment;
    using BlazorShop.Domain.Entities.Payment;
    using BlazorShop.Infrastructure.Data;
    using BlazorShop.Infrastructure.Services;
    using BlazorShop.Tests.TestUtilities;

    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.Logging.Abstractions;
    using Microsoft.Extensions.Options;

    using Moq;

    using Xunit;

    public sealed class StripeOrderReconcilerTests
    {
        private const string SessionId = "cs_sweep";
        private const string PaymentIntentId = "pi_sweep";

        private readonly Mock<IPaymentService> _payment = new(MockBehavior.Strict);
        private readonly Mock<IPaymentTransactionStore> _store = new(MockBehavior.Strict);
        private readonly Mock<IStripePaymentStateTransitionService> _transitions = new(MockBehavior.Strict);
        private readonly InMemoryContextFactory _contexts = new();

        [Theory]
        [InlineData(StripePaymentRecoveryOutcome.Paid, PaymentTransactionStatus.Paid, StripeOrderReconciliationOutcome.ReconciledPaid)]
        [InlineData(StripePaymentRecoveryOutcome.Expired, PaymentTransactionStatus.Cancelled, StripeOrderReconciliationOutcome.ReconciledCancelled)]
        public async Task ConfirmedStripeOutcome_BindsTheIntentAndAppliesTheMatchingTransition(
            StripePaymentRecoveryOutcome stripeOutcome,
            PaymentTransactionStatus expectedTarget,
            StripeOrderReconciliationOutcome expected)
        {
            var seed = await SeedAsync();
            SetupRecovery(stripeOutcome);
            SetupIdentity(seed, PaymentProviderIdentityPersistenceOutcome.Persisted);
            _transitions.Setup(service => service.TransitionAsync(seed.PaymentTransactionId, expectedTarget, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new StripePaymentStateTransitionResult(StripePaymentStateTransitionOutcome.Applied, expectedTarget));

            var result = await CreateReconciler().ReconcileAsync(seed.OrderId);

            Assert.Equal(expected, result.Outcome);
            Assert.Equal(expectedTarget, result.PaymentStatus);
            Assert.Equal(seed.PaymentTransactionId, result.PaymentTransactionId);
            _payment.Verify(
                service => service.RecoverAsync(
                    It.Is<StripePaymentRecoveryRequest>(request => request.ProviderSessionId == SessionId
                        && request.Initialization.OrderId == seed.OrderId
                        && request.Initialization.PaymentTransactionId == seed.PaymentTransactionId),
                    It.IsAny<CancellationToken>()),
                Times.Once);
            _transitions.Verify(
                service => service.TransitionAsync(seed.PaymentTransactionId, expectedTarget, It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Fact]
        public async Task OpenSession_KeepsStockReserved()
        {
            var seed = await SeedAsync();
            SetupRecovery(StripePaymentRecoveryOutcome.Open);

            var result = await CreateReconciler().ReconcileAsync(seed.OrderId);

            Assert.Equal(StripeOrderReconciliationOutcome.StillOpen, result.Outcome);
            Assert.Equal(PaymentTransactionStatus.Pending, result.PaymentStatus);
            AssertNoLocalWrites();
        }

        [Fact]
        public async Task UnresolvedStripeState_KeepsStockReserved()
        {
            var seed = await SeedAsync();
            SetupRecovery(StripePaymentRecoveryOutcome.Unresolved);

            var result = await CreateReconciler().ReconcileAsync(seed.OrderId);

            Assert.Equal(StripeOrderReconciliationOutcome.Unresolved, result.Outcome);
            AssertNoLocalWrites();
        }

        [Fact]
        public async Task ProviderException_IsUnresolved_AndKeepsStockReserved()
        {
            var seed = await SeedAsync();
            _payment.Setup(service => service.RecoverAsync(It.IsAny<StripePaymentRecoveryRequest>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new HttpRequestException("Stripe unreachable"));

            var result = await CreateReconciler().ReconcileAsync(seed.OrderId);

            Assert.Equal(StripeOrderReconciliationOutcome.Unresolved, result.Outcome);
            AssertNoLocalWrites();
        }

        [Fact]
        public async Task ProviderTimeout_IsUnresolved_ButCallerCancellationPropagates()
        {
            var seed = await SeedAsync();
            _payment.Setup(service => service.RecoverAsync(It.IsAny<StripePaymentRecoveryRequest>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new OperationCanceledException());

            var timedOut = await CreateReconciler().ReconcileAsync(seed.OrderId);
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();

            Assert.Equal(StripeOrderReconciliationOutcome.Unresolved, timedOut.Outcome);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => CreateReconciler().ReconcileAsync(seed.OrderId, cancelled.Token));
            AssertNoLocalWrites();
        }

        [Theory]
        [InlineData(PaymentTransactionStatus.Paid)]
        [InlineData(PaymentTransactionStatus.Failed)]
        [InlineData(PaymentTransactionStatus.Cancelled)]
        public async Task TerminalTransaction_ReturnsAlreadyTerminal_WithoutCallingStripe(PaymentTransactionStatus status)
        {
            var seed = await SeedAsync(transactionStatus: status);

            var result = await CreateReconciler().ReconcileAsync(seed.OrderId);

            Assert.Equal(StripeOrderReconciliationOutcome.AlreadyTerminal, result.Outcome);
            Assert.Equal(status, result.PaymentStatus);
            AssertStripeNotCalled();
        }

        [Fact]
        public async Task StripeDisabled_ReturnsStripeDisabled_WithoutCallingStripeOrWriting()
        {
            var seed = await SeedAsync();

            var result = await CreateReconciler(stripeEnabled: false).ReconcileAsync(seed.OrderId);

            Assert.Equal(StripeOrderReconciliationOutcome.StripeDisabled, result.Outcome);
            AssertStripeNotCalled();
        }

        [Fact]
        public async Task Demo_WithStripeEnabled_ReturnsStripeDisabled_WithoutCallingStripeOrWriting()
        {
            var seed = await SeedAsync();

            var result = await CreateReconciler(demo: true).ReconcileAsync(seed.OrderId);

            Assert.Equal(StripeOrderReconciliationOutcome.StripeDisabled, result.Outcome);
            AssertStripeNotCalled();
        }

        [Theory]
        [InlineData(null)]
        [InlineData("  ")]
        public async Task MissingProviderSession_IsNeverSentToStripeOrReleased(string? sessionId)
        {
            var seed = await SeedAsync(providerSessionId: sessionId);

            var result = await CreateReconciler().ReconcileAsync(seed.OrderId);

            Assert.Equal(StripeOrderReconciliationOutcome.MissingProviderSession, result.Outcome);
            AssertStripeNotCalled();
        }

        [Fact]
        public async Task MissingSnapshot_IsNeverSentToStripeOrReleased()
        {
            var seed = await SeedAsync(writeSnapshot: false);

            var result = await CreateReconciler().ReconcileAsync(seed.OrderId);

            Assert.Equal(StripeOrderReconciliationOutcome.MissingInitializationSnapshot, result.Outcome);
            AssertStripeNotCalled();
        }

        [Fact]
        public async Task SnapshotForAnotherTransaction_IsUnresolved_WithoutCallingStripe()
        {
            var seed = await SeedAsync(snapshotTransactionId: Guid.NewGuid());

            var result = await CreateReconciler().ReconcileAsync(seed.OrderId);

            Assert.Equal(StripeOrderReconciliationOutcome.Unresolved, result.Outcome);
            AssertStripeNotCalled();
        }

        [Fact]
        public async Task OrderNoLongerAwaitingPayment_IsUnresolved_WithoutCallingStripe()
        {
            var seed = await SeedAsync(orderPaymentStatus: OrderPaymentStatus.Cancelled);

            var result = await CreateReconciler().ReconcileAsync(seed.OrderId);

            Assert.Equal(StripeOrderReconciliationOutcome.Unresolved, result.Outcome);
            AssertStripeNotCalled();
        }

        [Fact]
        public async Task OrderWithoutStripeTransaction_IsNotFound()
        {
            var result = await CreateReconciler().ReconcileAsync(Guid.NewGuid());

            Assert.Equal(StripeOrderReconciliationOutcome.NotFound, result.Outcome);
            AssertStripeNotCalled();
        }

        [Fact]
        public async Task WebhookWinningTheRace_IsReportedAsAlreadyTerminal()
        {
            var seed = await SeedAsync();
            SetupRecovery(StripePaymentRecoveryOutcome.Expired);
            SetupIdentity(seed, PaymentProviderIdentityPersistenceOutcome.AlreadyPersisted);
            _transitions.Setup(service => service.TransitionAsync(seed.PaymentTransactionId, PaymentTransactionStatus.Cancelled, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new StripePaymentStateTransitionResult(
                    StripePaymentStateTransitionOutcome.AlreadyTerminal,
                    PaymentTransactionStatus.Paid));

            var result = await CreateReconciler().ReconcileAsync(seed.OrderId);

            Assert.Equal(StripeOrderReconciliationOutcome.AlreadyTerminal, result.Outcome);
            Assert.Equal(PaymentTransactionStatus.Paid, result.PaymentStatus);
        }

        [Fact]
        public async Task TransactionTerminalizedWhileBindingTheIntent_SkipsTheTransition()
        {
            var seed = await SeedAsync();
            SetupRecovery(StripePaymentRecoveryOutcome.Paid);
            SetupIdentity(seed, PaymentProviderIdentityPersistenceOutcome.AlreadyPersisted, PaymentTransactionStatus.Paid);

            var result = await CreateReconciler().ReconcileAsync(seed.OrderId);

            Assert.Equal(StripeOrderReconciliationOutcome.AlreadyTerminal, result.Outcome);
            Assert.Equal(PaymentTransactionStatus.Paid, result.PaymentStatus);
            _transitions.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task ContradictingProviderIdentity_IsUnresolved_AndNeverTransitions()
        {
            var seed = await SeedAsync();
            SetupRecovery(StripePaymentRecoveryOutcome.Expired);
            SetupIdentity(seed, PaymentProviderIdentityPersistenceOutcome.Conflict);

            var result = await CreateReconciler().ReconcileAsync(seed.OrderId);

            Assert.Equal(StripeOrderReconciliationOutcome.Unresolved, result.Outcome);
            _transitions.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task TransitionException_IsUnresolved()
        {
            var seed = await SeedAsync();
            SetupRecovery(StripePaymentRecoveryOutcome.Expired);
            SetupIdentity(seed, PaymentProviderIdentityPersistenceOutcome.Persisted);
            _transitions.Setup(service => service.TransitionAsync(seed.PaymentTransactionId, PaymentTransactionStatus.Cancelled, It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("database unavailable"));

            var result = await CreateReconciler().ReconcileAsync(seed.OrderId);

            Assert.Equal(StripeOrderReconciliationOutcome.Unresolved, result.Outcome);
        }

        private StripeOrderReconciler CreateReconciler(bool stripeEnabled = true, bool demo = false) => new(
            _contexts,
            _payment.Object,
            _store.Object,
            _transitions.Object,
            Options.Create(new StripeOptions { Enabled = stripeEnabled }),
            demo ? FakeDemoRequestContext.Demo : FakeDemoRequestContext.Store,
            NullLogger<StripeOrderReconciler>.Instance);

        private void SetupRecovery(StripePaymentRecoveryOutcome outcome) =>
            _payment.Setup(service => service.RecoverAsync(It.IsAny<StripePaymentRecoveryRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new StripePaymentRecoveryResult(outcome, PaymentIntentId, "test"));

        private void SetupIdentity(
            Seed seed,
            PaymentProviderIdentityPersistenceOutcome outcome,
            PaymentTransactionStatus status = PaymentTransactionStatus.Pending) =>
            _store.Setup(store => store.PersistProviderIdentityAsync(seed.PaymentTransactionId, SessionId, PaymentIntentId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new PaymentProviderIdentityPersistenceResult(outcome, status));

        private void AssertNoLocalWrites()
        {
            _store.VerifyNoOtherCalls();
            _transitions.VerifyNoOtherCalls();
        }

        private void AssertStripeNotCalled()
        {
            _payment.VerifyNoOtherCalls();
            AssertNoLocalWrites();
        }

        private async Task<Seed> SeedAsync(
            PaymentTransactionStatus transactionStatus = PaymentTransactionStatus.Pending,
            OrderPaymentStatus orderPaymentStatus = OrderPaymentStatus.Pending,
            string? providerSessionId = SessionId,
            bool writeSnapshot = true,
            Guid? snapshotTransactionId = null)
        {
            var orderId = Guid.NewGuid();
            var transactionId = Guid.NewGuid();
            await using var db = _contexts.CreateDbContext();
            db.Orders.Add(new Order
            {
                Id = orderId,
                UserId = "customer-1",
                PaymentMethod = OrderPaymentMethod.Stripe,
                PaymentStatus = orderPaymentStatus,
                Reference = "STRIPE-SWEEP-1",
                Currency = "EUR",
                TotalAmount = 25m,
            });
            db.PaymentTransactions.Add(new PaymentTransaction
            {
                Id = transactionId,
                OrderId = orderId,
                Provider = PaymentProviderNames.Stripe,
                ProviderSessionId = providerSessionId,
                ExpectedAmountMinor = 2500,
                Currency = "EUR",
                Status = transactionStatus,
            });
            if (writeSnapshot)
            {
                db.CheckoutIdempotencyRecords.Add(new CheckoutIdempotencyRecord
                {
                    UserId = "customer-1",
                    IdempotencyKey = Guid.NewGuid(),
                    RequestFingerprint = "fingerprint",
                    OrderId = orderId,
                    OrderReference = "STRIPE-SWEEP-1",
                    State = CheckoutIdempotencyState.Completed,
                    ProviderInitializationStartedOn = DateTime.UtcNow.AddHours(-2),
                    ProviderInitializationJson = JsonSerializer.Serialize(
                        CreateInitialization(orderId, snapshotTransactionId ?? transactionId),
                        new JsonSerializerOptions(JsonSerializerDefaults.Web)),
                });
            }

            await db.SaveChangesAsync();
            return new Seed(orderId, transactionId);
        }

        private static StripeCheckoutInitialization CreateInitialization(Guid orderId, Guid transactionId) => new(
            3,
            orderId,
            "STRIPE-SWEEP-1",
            transactionId,
            2500,
            "EUR",
            ["card"],
            "payment",
            [new StripeCheckoutLineItem(Guid.NewGuid(), null, "Camera", null, 1, 2500, "eur")],
            "https://shop.example.com/payment-success",
            "https://shop.example.com/payment-cancel",
            DateTime.UtcNow.AddHours(-1));

        private sealed record Seed(Guid OrderId, Guid PaymentTransactionId);

        private sealed class InMemoryContextFactory : IDbContextFactory<AppDbContext>
        {
            private readonly DbContextOptions<AppDbContext> _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase($"stripe-order-reconciler-{Guid.NewGuid():N}")
                .Options;

            public AppDbContext CreateDbContext() => new(_options);
        }
    }
}
