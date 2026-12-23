namespace BlazorShop.Tests.Infrastructure.PostgreSql
{
    using System.Text.Json;

    using BlazorShop.Application.DTOs.Payment;
    using BlazorShop.Application.Options;
    using BlazorShop.Application.Services.Contracts.Payment;
    using BlazorShop.Application.Services.Payment;
    using BlazorShop.Domain.Contracts.Payment;
    using BlazorShop.Domain.Entities.Payment;
    using BlazorShop.Infrastructure.Services;

    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.Logging.Abstractions;
    using Microsoft.Extensions.Options;

    using Xunit;

    // Abandoned-checkout sweeper (WP4a). Kept in this class so the CI PostgreSQL 16 filter
    // runs these tests too.
    public sealed partial class CheckoutIdempotencyPostgreSqlTests
    {
        // Past the 35-minute session expiry plus the 10-minute grace of a checkout placed now.
        private static readonly TimeSpan AfterSessionExpiry = TimeSpan.FromHours(2);

        [Fact]
        public async Task Sweeper_ExpiredCheckout_ReleasesStockOnce_AndReplaySettlesWithoutANewOrder()
        {
            var placed = await PlaceAbandonedCardCheckoutAsync(StripePaymentRecoveryOutcome.Expired);
            var sweeper = CreateSweeper(placed.Provider, clockOffset: AfterSessionExpiry);

            var first = await sweeper.SweepOnceAsync();
            var second = await sweeper.SweepOnceAsync();
            var replay = await ExecuteAsync(placed.Checkout, "customer-1", placed.Key, placed.Provider);

            Assert.Equal(StripeCheckoutSweepStatus.Completed, first.Status);
            var result = Assert.Single(first.Results);
            Assert.Equal(StripeOrderReconciliationOutcome.ReconciledCancelled, result.Outcome);
            Assert.Equal(placed.OrderId, result.OrderId);
            Assert.Empty(second.Results);
            Assert.Single(placed.Provider.RecoveryCalls);
            await AssertSweptStateAsync(
                placed,
                PaymentTransactionStatus.Cancelled,
                OrderPaymentStatus.Cancelled,
                InventoryReservationStatus.Released,
                expectedStock: 2);
            Assert.False(replay.Success);
            Assert.True(replay.IsReplay);
            Assert.Contains("expired or was cancelled", replay.Message, StringComparison.Ordinal);
            Assert.Single(placed.Provider.Calls);
            await using var context = _database.CreateContext();
            Assert.Equal(1, await context.Orders.CountAsync());
        }

        [Fact]
        public async Task Sweeper_CheckoutPaidWithAMissedWebhook_CompletesTheOrderWithoutRestock_AndReplaySettles()
        {
            var placed = await PlaceAbandonedCardCheckoutAsync(StripePaymentRecoveryOutcome.Paid);

            var sweep = await CreateSweeper(placed.Provider, clockOffset: AfterSessionExpiry).SweepOnceAsync();
            var replay = await ExecuteAsync(placed.Checkout, "customer-1", placed.Key, placed.Provider);

            Assert.Equal(StripeOrderReconciliationOutcome.ReconciledPaid, Assert.Single(sweep.Results).Outcome);
            await AssertSweptStateAsync(
                placed,
                PaymentTransactionStatus.Paid,
                OrderPaymentStatus.Paid,
                InventoryReservationStatus.Consumed,
                expectedStock: 1);
            Assert.True(replay.Success, replay.Message);
            Assert.True(replay.IsReplay);
            Assert.Equal(CheckoutStatus.Confirmed, replay.Payload!.Status);
            Assert.Null(replay.Payload.RedirectUrl);
            Assert.Single(placed.Provider.Calls);
            await using var context = _database.CreateContext();
            Assert.Equal(1, await context.Orders.CountAsync());
        }

        [Theory]
        [InlineData(StripePaymentRecoveryOutcome.Open, StripeOrderReconciliationOutcome.StillOpen)]
        [InlineData(StripePaymentRecoveryOutcome.Unresolved, StripeOrderReconciliationOutcome.Unresolved)]
        public async Task Sweeper_UnconfirmedStripeState_KeepsStockReserved(
            StripePaymentRecoveryOutcome stripeOutcome,
            StripeOrderReconciliationOutcome expected)
        {
            var placed = await PlaceAbandonedCardCheckoutAsync(stripeOutcome);

            var sweep = await CreateSweeper(placed.Provider, clockOffset: AfterSessionExpiry).SweepOnceAsync();

            Assert.Equal(expected, Assert.Single(sweep.Results).Outcome);
            await AssertStillReservedAsync(placed);
        }

        [Fact]
        public async Task Sweeper_ProviderException_KeepsStockReserved_AndSweepsTheRest()
        {
            var placed = await PlaceAbandonedCardCheckoutAsync(
                recovery: _ => throw new HttpRequestException("Stripe unreachable"));

            var sweep = await CreateSweeper(placed.Provider, clockOffset: AfterSessionExpiry).SweepOnceAsync();

            Assert.Equal(StripeCheckoutSweepStatus.Completed, sweep.Status);
            Assert.Equal(StripeOrderReconciliationOutcome.Unresolved, Assert.Single(sweep.Results).Outcome);
            await AssertStillReservedAsync(placed);
        }

        [Fact]
        public async Task Sweeper_CheckoutWithoutStripeSessionId_IsCountedForManualReview_AndNeverReleased()
        {
            var placed = await PlaceAbandonedCardCheckoutAsync(StripePaymentRecoveryOutcome.Expired);
            await using (var context = _database.CreateContext())
            {
                await context.PaymentTransactions.ExecuteUpdateAsync(setters => setters
                    .SetProperty(transaction => transaction.ProviderSessionId, (string?)null)
                    .SetProperty(transaction => transaction.ProviderPaymentIntentId, (string?)null));
            }

            var sweep = await CreateSweeper(placed.Provider, clockOffset: AfterSessionExpiry).SweepOnceAsync();

            Assert.Equal(StripeCheckoutSweepStatus.Completed, sweep.Status);
            Assert.Empty(sweep.Results);
            Assert.Equal(1, sweep.AwaitingManualReview);
            Assert.Empty(placed.Provider.RecoveryCalls);
            await AssertStillReservedAsync(placed);
        }

        [Fact]
        public async Task Sweeper_WhenStripeIsDisabled_DoesNothing()
        {
            var placed = await PlaceAbandonedCardCheckoutAsync(StripePaymentRecoveryOutcome.Expired);

            var sweep = await CreateSweeper(placed.Provider, clockOffset: AfterSessionExpiry, stripeEnabled: false)
                .SweepOnceAsync();

            Assert.Equal(StripeCheckoutSweepStatus.StripeDisabled, sweep.Status);
            Assert.Empty(placed.Provider.RecoveryCalls);
            await AssertStillReservedAsync(placed);
        }

        [Fact]
        public async Task Sweeper_CheckoutNotYetPastExpiryPlusGrace_IsLeftAlone()
        {
            var placed = await PlaceAbandonedCardCheckoutAsync(StripePaymentRecoveryOutcome.Expired);

            // 44 minutes: past the SQL pre-filter (31 + 10) but not past 35 + 10.
            var sweep = await CreateSweeper(placed.Provider, clockOffset: TimeSpan.FromMinutes(44)).SweepOnceAsync();

            Assert.Empty(sweep.Results);
            Assert.Empty(placed.Provider.RecoveryCalls);
            await AssertStillReservedAsync(placed);
        }

        [Fact]
        public async Task Sweeper_LegacyVersion2Snapshot_WaitsForStripesDefault24HoursPlusGrace()
        {
            var placed = await PlaceAbandonedCardCheckoutAsync(StripePaymentRecoveryOutcome.Expired);
            await using (var context = _database.CreateContext())
            {
                var record = await context.CheckoutIdempotencyRecords.SingleAsync();
                var serializerOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
                var initialization = JsonSerializer.Deserialize<StripeCheckoutInitialization>(
                    record.ProviderInitializationJson!,
                    serializerOptions)!;
                Assert.NotNull(initialization.ExpiresAtUtc);
                record.ProviderInitializationJson = JsonSerializer.Serialize(
                    initialization with { Version = 2, ExpiresAtUtc = null },
                    serializerOptions);
                await context.SaveChangesAsync();
            }

            var atTwoHours = await CreateSweeper(placed.Provider, clockOffset: TimeSpan.FromHours(2)).SweepOnceAsync();
            var atTwentyFourHours = await CreateSweeper(placed.Provider, clockOffset: TimeSpan.FromHours(24))
                .SweepOnceAsync();
            Assert.Empty(atTwoHours.Results);
            Assert.Empty(atTwentyFourHours.Results);
            Assert.Empty(placed.Provider.RecoveryCalls);
            await AssertStillReservedAsync(placed);

            var pastGrace = await CreateSweeper(placed.Provider, clockOffset: TimeSpan.FromHours(24) + TimeSpan.FromMinutes(11))
                .SweepOnceAsync();

            Assert.Equal(StripeOrderReconciliationOutcome.ReconciledCancelled, Assert.Single(pastGrace.Results).Outcome);
            await AssertSweptStateAsync(
                placed,
                PaymentTransactionStatus.Cancelled,
                OrderPaymentStatus.Cancelled,
                InventoryReservationStatus.Released,
                expectedStock: 2);
        }

        [Fact]
        public async Task Sweeper_UnresolvedOldestCheckout_IsBackedOff_SoTheNextTickSweepsTheNextOne()
        {
            await _database.ResetDatabaseAsync();
            var productId = await SeedProductAsync(quantity: 4);
            var checkout = CreateCheckout(PaymentMethodIds.CreditCard, productId, quantity: 1);
            string? stuckSession = null;
            var provider = new RecordingPaymentService(
                call => Task.FromResult(new PaymentInitializationResult(true, $"https://checkout.stripe.test/{call.ProviderIdempotencyKey}")),
                request => Task.FromResult(new StripePaymentRecoveryResult(
                    request.ProviderSessionId == stuckSession
                        ? StripePaymentRecoveryOutcome.Unresolved
                        : StripePaymentRecoveryOutcome.Expired,
                    request.ProviderPaymentIntentId)));
            var oldest = await ExecuteAsync(checkout, "customer-1", Guid.NewGuid(), provider);
            var newer = await ExecuteAsync(checkout, "customer-1", Guid.NewGuid(), provider);
            Assert.True(oldest.Success, oldest.Message);
            Assert.True(newer.Success, newer.Message);
            await using (var context = _database.CreateContext())
            {
                // Make the order of the two candidates explicit.
                await context.PaymentTransactions
                    .Where(transaction => transaction.OrderId == oldest.Payload!.OrderId)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(transaction => transaction.CreatedOn, transaction => transaction.CreatedOn.AddSeconds(-30)));
                stuckSession = (await context.PaymentTransactions
                    .SingleAsync(transaction => transaction.OrderId == oldest.Payload!.OrderId)).ProviderSessionId;
            }

            var state = new StripeCheckoutSweepState();
            var sweeper = CreateSweeper(provider, clockOffset: AfterSessionExpiry, batchSize: 1, state: state);
            var firstTick = await sweeper.SweepOnceAsync();
            var secondTick = await sweeper.SweepOnceAsync();
            var thirdTick = await sweeper.SweepOnceAsync();

            var stuck = Assert.Single(firstTick.Results);
            Assert.Equal(oldest.Payload!.OrderId, stuck.OrderId);
            Assert.Equal(StripeOrderReconciliationOutcome.Unresolved, stuck.Outcome);
            var swept = Assert.Single(secondTick.Results);
            Assert.Equal(newer.Payload!.OrderId, swept.OrderId);
            Assert.Equal(StripeOrderReconciliationOutcome.ReconciledCancelled, swept.Outcome);
            Assert.Empty(thirdTick.Results);
            Assert.Equal(2, provider.RecoveryCalls.Count);
            await using var assertionContext = _database.CreateContext();
            Assert.Equal(
                PaymentTransactionStatus.Pending,
                (await assertionContext.PaymentTransactions.SingleAsync(transaction => transaction.OrderId == oldest.Payload.OrderId)).Status);
            Assert.Equal(3, (await assertionContext.Products.FindAsync(productId))!.Quantity);

            // Once the back-off ends the stuck checkout is tried again.
            var afterBackoff = await CreateSweeper(
                    provider,
                    clockOffset: AfterSessionExpiry + StripeCheckoutSweepState.RetryBackoff + TimeSpan.FromSeconds(1),
                    batchSize: 1,
                    state: state)
                .SweepOnceAsync();
            Assert.Equal(oldest.Payload.OrderId, Assert.Single(afterBackoff.Results).OrderId);
        }

        [Fact]
        public async Task Sweeper_ConcurrentTick_IsSkippedByTheAdvisoryLock_AndStockIsRestoredOnce()
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var placed = await PlaceAbandonedCardCheckoutAsync(recovery: async request =>
            {
                entered.TrySetResult();
                await release.Task;
                return new StripePaymentRecoveryResult(StripePaymentRecoveryOutcome.Expired, request.ProviderPaymentIntentId);
            });

            // Two instances: separate sweepers and separate in-memory state.
            var holder = CreateSweeper(placed.Provider, clockOffset: AfterSessionExpiry).SweepOnceAsync();
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var contender = await CreateSweeper(placed.Provider, clockOffset: AfterSessionExpiry).SweepOnceAsync();
            release.SetResult();
            var held = await holder;
            var afterRelease = await CreateSweeper(placed.Provider, clockOffset: AfterSessionExpiry).SweepOnceAsync();

            Assert.Equal(StripeCheckoutSweepStatus.LockNotAcquired, contender.Status);
            Assert.Equal(StripeOrderReconciliationOutcome.ReconciledCancelled, Assert.Single(held.Results).Outcome);
            Assert.Equal(StripeCheckoutSweepStatus.Completed, afterRelease.Status);
            Assert.Empty(afterRelease.Results);
            Assert.Single(placed.Provider.RecoveryCalls);
            await AssertSweptStateAsync(
                placed,
                PaymentTransactionStatus.Cancelled,
                OrderPaymentStatus.Cancelled,
                InventoryReservationStatus.Released,
                expectedStock: 2);
        }

        [Fact]
        public async Task Sweeper_RacingTheExpiredWebhook_RestoresStockExactlyOnce()
        {
            PlacedCardCheckout? placed = null;
            placed = await PlaceAbandonedCardCheckoutAsync(recovery: async request =>
            {
                // The webhook for the same expiry lands while the sweeper is talking to Stripe.
                var outcome = await CreateStripeReconciliationService().ReconcileAsync(
                    CreateStripeEvent(
                        new AmbiguousStripeCheckoutSeed(
                            placed!.Checkout,
                            placed.Key,
                            placed.Provider,
                            placed.ProductId,
                            placed.OrderId,
                            placed.PaymentTransactionId,
                            placed.ExpectedAmountMinor,
                            placed.Currency),
                        "evt_sweeper_race_expired",
                        "checkout.session.expired",
                        "unpaid") with
                    {
                        SessionId = request.ProviderSessionId,
                        PaymentIntentId = request.ProviderPaymentIntentId,
                    });
                Assert.Equal(StripePaymentReconciliationOutcome.Processed, outcome);
                return new StripePaymentRecoveryResult(StripePaymentRecoveryOutcome.Expired, request.ProviderPaymentIntentId);
            });

            var sweep = await CreateSweeper(placed.Provider, clockOffset: AfterSessionExpiry).SweepOnceAsync();

            var result = Assert.Single(sweep.Results);
            Assert.Equal(StripeOrderReconciliationOutcome.AlreadyTerminal, result.Outcome);
            Assert.Equal(PaymentTransactionStatus.Cancelled, result.PaymentStatus);
            await AssertSweptStateAsync(
                placed,
                PaymentTransactionStatus.Cancelled,
                OrderPaymentStatus.Cancelled,
                InventoryReservationStatus.Released,
                expectedStock: 2);
        }

        private Task<PlacedCardCheckout> PlaceAbandonedCardCheckoutAsync(StripePaymentRecoveryOutcome stripeOutcome) =>
            PlaceAbandonedCardCheckoutAsync(recovery: request => Task.FromResult(
                new StripePaymentRecoveryResult(stripeOutcome, request.ProviderPaymentIntentId)));

        /// <summary>Places one card checkout (stock 2 → 1 reserved) through the real orchestrator.</summary>
        private async Task<PlacedCardCheckout> PlaceAbandonedCardCheckoutAsync(
            Func<StripePaymentRecoveryRequest, Task<StripePaymentRecoveryResult>> recovery)
        {
            await _database.ResetDatabaseAsync();
            var productId = await SeedProductAsync(quantity: 2);
            var checkout = CreateCheckout(PaymentMethodIds.CreditCard, productId, quantity: 1);
            var provider = new RecordingPaymentService(
                call => Task.FromResult(new PaymentInitializationResult(true, $"https://checkout.stripe.test/{call.ProviderIdempotencyKey}")),
                recovery);
            var key = Guid.NewGuid();
            var placed = await ExecuteAsync(checkout, "customer-1", key, provider);
            Assert.True(placed.Success, placed.Message);
            Assert.Equal(CheckoutStatus.PendingPayment, placed.Payload!.Status);
            await using var context = _database.CreateContext();
            var transaction = await context.PaymentTransactions.SingleAsync();
            Assert.False(string.IsNullOrWhiteSpace(transaction.ProviderSessionId));
            Assert.Equal(1, (await context.Products.FindAsync(productId))!.Quantity);
            return new PlacedCardCheckout(
                checkout,
                key,
                provider,
                productId,
                transaction.OrderId,
                transaction.Id,
                transaction.ExpectedAmountMinor,
                transaction.Currency);
        }

        private StripeCheckoutSweeper CreateSweeper(
            IPaymentService provider,
            TimeSpan clockOffset,
            int batchSize = 20,
            bool stripeEnabled = true,
            StripeCheckoutSweepState? state = null)
        {
            var contexts = _database.CreateContextFactory();
            var stripe = Options.Create(new StripeOptions { Enabled = stripeEnabled });
            var reconciler = new StripeOrderReconciler(
                contexts,
                provider,
                new PaymentTransactionStore(contexts),
                CreateStripeTransitionService(),
                stripe,
                TestUtilities.FakeDemoRequestContext.Store,
                NullLogger<StripeOrderReconciler>.Instance);
            return new StripeCheckoutSweeper(
                contexts,
                reconciler,
                stripe,
                Options.Create(new StripeCheckoutSweeperOptions { BatchSize = batchSize, GraceMinutes = 10 }),
                state ?? new StripeCheckoutSweepState(),
                new ShiftedTimeProvider(clockOffset),
                NullLogger<StripeCheckoutSweeper>.Instance);
        }

        private async Task AssertSweptStateAsync(
            PlacedCardCheckout placed,
            PaymentTransactionStatus paymentStatus,
            OrderPaymentStatus orderStatus,
            InventoryReservationStatus reservationStatus,
            int expectedStock)
        {
            await using var context = _database.CreateContext();
            Assert.Equal(paymentStatus, (await context.PaymentTransactions.FindAsync(placed.PaymentTransactionId))!.Status);
            Assert.Equal(orderStatus, (await context.Orders.FindAsync(placed.OrderId))!.PaymentStatus);
            Assert.Equal(reservationStatus, (await context.InventoryReservations.SingleAsync()).Status);
            Assert.Equal(expectedStock, (await context.Products.FindAsync(placed.ProductId))!.Quantity);
            Assert.Single(await context.PaymentTransactions.ToListAsync());
        }

        private Task AssertStillReservedAsync(PlacedCardCheckout placed) => AssertSweptStateAsync(
            placed,
            PaymentTransactionStatus.Pending,
            OrderPaymentStatus.Pending,
            InventoryReservationStatus.Reserved,
            expectedStock: 1);

        private sealed record PlacedCardCheckout(
            Checkout Checkout,
            Guid Key,
            RecordingPaymentService Provider,
            Guid ProductId,
            Guid OrderId,
            Guid PaymentTransactionId,
            long ExpectedAmountMinor,
            string Currency);

        private sealed class ShiftedTimeProvider(TimeSpan offset) : TimeProvider
        {
            public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + offset;
        }
    }
}
