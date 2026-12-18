namespace BlazorShop.Infrastructure.Services
{
    using System.Data;

    using BlazorShop.Application.Services.Payment;
    using BlazorShop.Domain.Contracts.Payment;
    using BlazorShop.Domain.Entities.Payment;
    using BlazorShop.Infrastructure.Data;

    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.Logging;

    public sealed class StripePaymentReconciliationService : IStripePaymentReconciliationService
    {
        private const string CheckoutCompleted = "checkout.session.completed";
        private const string CheckoutAsyncPaymentSucceeded = "checkout.session.async_payment_succeeded";
        private const string CheckoutAsyncPaymentFailed = "checkout.session.async_payment_failed";
        private const string CheckoutExpired = "checkout.session.expired";

        // PaymentProviderEvents.FailureReason column length.
        private const int FailureReasonMaxLength = 1000;

        private readonly IDbContextFactory<AppDbContext> _contextFactory;
        private readonly ILogger<StripePaymentReconciliationService> _logger;

        public StripePaymentReconciliationService(
            IDbContextFactory<AppDbContext> contextFactory,
            ILogger<StripePaymentReconciliationService> logger)
        {
            _contextFactory = contextFactory;
            _logger = logger;
        }

        public async Task<StripePaymentReconciliationOutcome> ReconcileAsync(
            StripeWebhookEventData providerEvent,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(providerEvent);

            await using var strategyContext = await _contextFactory.CreateDbContextAsync(cancellationToken);
            var executionStrategy = strategyContext.Database.CreateExecutionStrategy();
            return await executionStrategy.ExecuteAsync(
                () => ReconcileWithinTransactionAsync(providerEvent, cancellationToken));
        }

        private async Task<StripePaymentReconciliationOutcome> ReconcileWithinTransactionAsync(
            StripeWebhookEventData providerEvent,
            CancellationToken cancellationToken)
        {
            // Keep this lock order stable: provider-event claim, provider-session advisory lock,
            // payment transaction, order, reservation, then product/variant inventory.
            await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);
            var receivedOn = DateTime.UtcNow;
            var ledgerId = Guid.NewGuid();
            var claimed = await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "PaymentProviderEvents"
                    ("Id", "Provider", "ProviderEventId", "EventType", "ProviderCreatedOn",
                     "ProcessingOutcome", "ReceivedOn")
                VALUES
                    ({ledgerId}, {PaymentProviderNames.Stripe}, {providerEvent.EventId}, {providerEvent.EventType},
                     {providerEvent.ProviderCreatedOn}, {PaymentProviderEventOutcome.Pending.ToString()}, {receivedOn})
                ON CONFLICT ("Provider", "ProviderEventId") DO NOTHING;
                """, cancellationToken);
            if (claimed == 0)
            {
                await transaction.CommitAsync(cancellationToken);
                _logger.LogInformation(
                    "Ignored duplicate Stripe event {StripeEventId}.",
                    providerEvent.EventId);
                return StripePaymentReconciliationOutcome.Duplicate;
            }

            if (!string.IsNullOrWhiteSpace(providerEvent.SessionId))
            {
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock(hashtextextended({providerEvent.SessionId}, 0));",
                    cancellationToken);
            }

            var ledger = await db.PaymentProviderEvents.SingleAsync(
                item => item.Id == ledgerId,
                cancellationToken);

            // Stripe reports money received: a contradiction with local state is then a payment
            // the shop holds but cannot match, which an operator must resolve (RequiresAttention).
            // Contradictions on unpaid events move no money and stay Rejected.
            var paidSignal = IsPaidSignal(providerEvent);
            var paymentTransaction = await ResolveAndLockTransactionAsync(db, providerEvent, cancellationToken);
            if (paymentTransaction is null)
            {
                return await RejectAsync(
                    db,
                    transaction,
                    ledger,
                    providerEvent,
                    "No local Stripe payment transaction matches the signed event correlation values.",
                    requiresAttention: paidSignal && ReferencesLocalIdentity(providerEvent),
                    cancellationToken);
            }

            ledger.PaymentTransactionId = paymentTransaction.Id;
            ledger.OrderId = paymentTransaction.OrderId;
            var order = (await db.Orders
                .FromSqlInterpolated($"SELECT *, xmin FROM \"Orders\" WHERE \"Id\" = {paymentTransaction.OrderId} FOR UPDATE")
                .ToListAsync(cancellationToken))
                .SingleOrDefault();
            if (order is null)
            {
                // Never point the ledger at a missing row; the ids stay in the diagnostics.
                ledger.OrderId = null;
                return await RejectAsync(
                    db,
                    transaction,
                    ledger,
                    providerEvent,
                    "The correlated local order does not exist.",
                    requiresAttention: paidSignal,
                    cancellationToken);
            }

            var identityFailure = ValidateOrderIdentity(providerEvent, paymentTransaction, order);
            if (identityFailure is not null)
            {
                return await RejectAsync(
                    db,
                    transaction,
                    ledger,
                    providerEvent,
                    identityFailure,
                    requiresAttention: paidSignal,
                    cancellationToken);
            }

            var monetaryFailure = ValidateMonetaryIdentity(providerEvent, paymentTransaction, order);
            if (monetaryFailure is not null)
            {
                return await RejectAsync(
                    db,
                    transaction,
                    ledger,
                    providerEvent,
                    monetaryFailure,
                    requiresAttention: paidSignal,
                    cancellationToken);
            }

            var target = ResolveTarget(providerEvent, paymentTransaction.ExpectedAmountMinor);
            if (target.RejectionReason is not null)
            {
                return await RejectAsync(
                    db,
                    transaction,
                    ledger,
                    providerEvent,
                    target.RejectionReason,
                    requiresAttention: paidSignal,
                    cancellationToken);
            }

            var providerIdentityFailure = await BindOrValidateProviderIdentityAsync(
                db,
                paymentTransaction,
                providerEvent,
                cancellationToken);
            if (providerIdentityFailure is not null)
            {
                return await RejectAsync(
                    db,
                    transaction,
                    ledger,
                    providerEvent,
                    providerIdentityFailure,
                    requiresAttention: paidSignal,
                    cancellationToken);
            }

            if (!target.Status.HasValue)
            {
                ledger.ProcessingOutcome = PaymentProviderEventOutcome.Ignored;
                ledger.FailureReason = target.IgnoreReason;
                ledger.ProcessedOn = DateTime.UtcNow;
                paymentTransaction.UpdatedOn = DateTime.UtcNow;
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                _logger.LogInformation(
                    "Recorded Stripe event {StripeEventId} as ignored for transaction {PaymentTransactionId}: {Reason}",
                    providerEvent.EventId,
                    paymentTransaction.Id,
                    target.IgnoreReason);
                return StripePaymentReconciliationOutcome.Ignored;
            }

            if (paymentTransaction.Status == target.Status.Value)
            {
                CompleteLedger(ledger, PaymentProviderEventOutcome.Processed, "The payment state was already applied.");
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return StripePaymentReconciliationOutcome.Processed;
            }

            if (paymentTransaction.Status != PaymentTransactionStatus.Pending)
            {
                // Paid after a local failure/cancellation: money taken for a released order.
                // Failed after Paid: an order treated as paid may ship without money.
                // Anything else (expiry after Paid, failure/expiry after another terminal state)
                // moves no money and stays Rejected.
                var moneyAtRisk =
                    (target.Status.Value == PaymentTransactionStatus.Paid
                        && paymentTransaction.Status is PaymentTransactionStatus.Failed or PaymentTransactionStatus.Cancelled)
                    || (target.Status.Value == PaymentTransactionStatus.Failed
                        && paymentTransaction.Status == PaymentTransactionStatus.Paid);
                return await RejectAsync(
                    db,
                    transaction,
                    ledger,
                    providerEvent,
                    $"Illegal payment transition {paymentTransaction.Status} -> {target.Status.Value}.",
                    requiresAttention: moneyAtRisk,
                    cancellationToken);
            }

            var paymentTransition = OrderLifecyclePolicy.GetStripeTerminalTransition(order, target.Status.Value);
            var inventoryResult = await InventoryReservationTransitionOperation.ApplyAsync(
                db,
                order,
                paymentTransition.OrderStatus,
                paymentTransition.PaymentStatus,
                paymentTransition.ReservationStatus,
                cancellationToken);
            if (inventoryResult.Outcome != InventoryTransitionOutcome.Applied)
            {
                return await RejectAsync(
                    db,
                    transaction,
                    ledger,
                    providerEvent,
                    inventoryResult.ErrorMessage
                    ?? $"Inventory transition was not legal: {inventoryResult.Outcome}.",
                    requiresAttention: target.Status.Value == PaymentTransactionStatus.Paid,
                    cancellationToken);
            }

            ApplyPaymentStatus(paymentTransaction, target.Status.Value);
            CompleteLedger(ledger, PaymentProviderEventOutcome.Processed, null);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            _logger.LogInformation(
                "Reconciled Stripe event {StripeEventId} for transaction {PaymentTransactionId}, order {OrderId}, amount {AmountMinor} {Currency}, status {PaymentStatus}.",
                providerEvent.EventId,
                paymentTransaction.Id,
                order.Id,
                paymentTransaction.ExpectedAmountMinor,
                paymentTransaction.Currency,
                paymentTransaction.Status);
            return StripePaymentReconciliationOutcome.Processed;
        }

        /// <summary>
        /// Stripe reports money received: a completed paid session, a succeeded async payment, or
        /// a zero-amount session that needed no payment.
        /// </summary>
        private static bool IsPaidSignal(StripeWebhookEventData providerEvent)
        {
            var noPaymentRequired = string.Equals(
                providerEvent.PaymentStatus,
                "no_payment_required",
                StringComparison.OrdinalIgnoreCase);
            if (string.Equals(providerEvent.EventType, CheckoutCompleted, StringComparison.Ordinal))
            {
                return string.Equals(providerEvent.PaymentStatus, "paid", StringComparison.OrdinalIgnoreCase)
                    || (noPaymentRequired && providerEvent.AmountTotal == 0);
            }

            return string.Equals(providerEvent.EventType, CheckoutAsyncPaymentSucceeded, StringComparison.Ordinal)
                && (!noPaymentRequired || providerEvent.AmountTotal == 0);
        }

        /// <summary>
        /// Whether the event names this shop's checkout (order or transaction GUIDs in metadata or
        /// client_reference_id). Events without them belong to another integration on the account.
        /// </summary>
        private static bool ReferencesLocalIdentity(StripeWebhookEventData providerEvent) =>
            providerEvent.OrderId.HasValue
            || providerEvent.PaymentTransactionId.HasValue
            || Guid.TryParse(providerEvent.ClientReferenceId, out _);

        private static async Task<PaymentTransaction?> ResolveAndLockTransactionAsync(
            AppDbContext db,
            StripeWebhookEventData providerEvent,
            CancellationToken cancellationToken)
        {
            if (providerEvent.PaymentTransactionId.HasValue)
            {
                return (await db.PaymentTransactions
                    .FromSqlInterpolated($"SELECT * FROM \"PaymentTransactions\" WHERE \"Id\" = {providerEvent.PaymentTransactionId.Value} AND \"Provider\" = {PaymentProviderNames.Stripe} FOR UPDATE")
                    .ToListAsync(cancellationToken))
                    .SingleOrDefault();
            }

            if (!string.IsNullOrWhiteSpace(providerEvent.SessionId))
            {
                return (await db.PaymentTransactions
                    .FromSqlInterpolated($"SELECT * FROM \"PaymentTransactions\" WHERE \"Provider\" = {PaymentProviderNames.Stripe} AND \"ProviderSessionId\" = {providerEvent.SessionId} FOR UPDATE")
                    .ToListAsync(cancellationToken))
                    .SingleOrDefault();
            }

            if (!string.IsNullOrWhiteSpace(providerEvent.PaymentIntentId))
            {
                return (await db.PaymentTransactions
                    .FromSqlInterpolated($"SELECT * FROM \"PaymentTransactions\" WHERE \"Provider\" = {PaymentProviderNames.Stripe} AND \"ProviderPaymentIntentId\" = {providerEvent.PaymentIntentId} FOR UPDATE")
                    .ToListAsync(cancellationToken))
                    .SingleOrDefault();
            }

            return null;
        }

        private static string? ValidateOrderIdentity(
            StripeWebhookEventData providerEvent,
            PaymentTransaction paymentTransaction,
            Order order)
        {
            if (providerEvent.PaymentTransactionId.HasValue
                && providerEvent.PaymentTransactionId.Value != paymentTransaction.Id)
            {
                return "payment_transaction_id metadata does not match the resolved payment transaction.";
            }

            if (providerEvent.OrderId.HasValue && providerEvent.OrderId.Value != paymentTransaction.OrderId)
            {
                return "order_id metadata does not match the payment transaction order.";
            }

            if (!string.IsNullOrWhiteSpace(providerEvent.ClientReferenceId)
                && (!Guid.TryParse(providerEvent.ClientReferenceId, out var clientOrderId)
                    || clientOrderId != paymentTransaction.OrderId))
            {
                return "Stripe ClientReferenceId does not match the payment transaction order.";
            }

            return order.Id != paymentTransaction.OrderId
                ? "The payment transaction and order identities disagree."
                : null;
        }

        private static string? ValidateMonetaryIdentity(
            StripeWebhookEventData providerEvent,
            PaymentTransaction paymentTransaction,
            Order order)
        {
            if (!string.Equals(order.Currency, paymentTransaction.Currency, StringComparison.Ordinal))
            {
                return "The immutable order and payment transaction currencies disagree.";
            }

            long orderAmountMinor;
            try
            {
                orderAmountMinor = CurrencyMoney.ToMinorUnits(order.TotalAmount, order.Currency);
            }
            catch (Exception exception) when (exception is ArgumentOutOfRangeException or OverflowException)
            {
                return "The immutable order amount cannot be represented in its currency.";
            }

            if (orderAmountMinor != paymentTransaction.ExpectedAmountMinor)
            {
                return "The immutable order total and payment transaction expected amount disagree.";
            }

            if (providerEvent.AmountTotal.HasValue
                && providerEvent.AmountTotal.Value != paymentTransaction.ExpectedAmountMinor)
            {
                return $"Stripe amount mismatch: expected {paymentTransaction.ExpectedAmountMinor}, received {providerEvent.AmountTotal.Value}.";
            }

            if (!string.IsNullOrWhiteSpace(providerEvent.Currency)
                && !string.Equals(
                    CurrencyMoney.NormalizeCurrency(providerEvent.Currency),
                    paymentTransaction.Currency,
                    StringComparison.Ordinal))
            {
                return $"Stripe currency mismatch: expected {paymentTransaction.Currency}, received {CurrencyMoney.NormalizeCurrency(providerEvent.Currency)}.";
            }

            return null;
        }

        private static async Task<string?> BindOrValidateProviderIdentityAsync(
            AppDbContext db,
            PaymentTransaction paymentTransaction,
            StripeWebhookEventData providerEvent,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(providerEvent.SessionId))
            {
                return "A recognized Stripe Checkout Session event has no SessionId.";
            }

            var bindSession = paymentTransaction.ProviderSessionId is null;
            if (!bindSession)
            {
                if (!string.Equals(
                    paymentTransaction.ProviderSessionId,
                    providerEvent.SessionId,
                    StringComparison.Ordinal))
                {
                    return "Stripe SessionId does not match the bound provider session.";
                }
            }
            else
            {
                if (providerEvent.PaymentTransactionId != paymentTransaction.Id
                    || providerEvent.OrderId != paymentTransaction.OrderId
                    || providerEvent.AmountTotal != paymentTransaction.ExpectedAmountMinor
                    || !string.Equals(
                        CurrencyMoney.NormalizeCurrency(providerEvent.Currency),
                        paymentTransaction.Currency,
                        StringComparison.Ordinal))
                {
                    return "An unbound Stripe session did not provide all matching transaction, order, amount, and currency values.";
                }

                var conflictingSession = await db.PaymentTransactions.AsNoTracking().AnyAsync(
                    item => item.Id != paymentTransaction.Id
                        && item.Provider == PaymentProviderNames.Stripe
                        && item.ProviderSessionId == providerEvent.SessionId,
                    cancellationToken);
                if (conflictingSession)
                {
                    return "Stripe SessionId is already bound to another payment transaction.";
                }

            }

            var bindPaymentIntent = false;
            if (!string.IsNullOrWhiteSpace(providerEvent.PaymentIntentId))
            {
                if (paymentTransaction.ProviderPaymentIntentId is not null
                    && !string.Equals(
                        paymentTransaction.ProviderPaymentIntentId,
                        providerEvent.PaymentIntentId,
                        StringComparison.Ordinal))
                {
                    return "Stripe PaymentIntentId does not match the bound provider payment intent.";
                }

                if (paymentTransaction.ProviderPaymentIntentId is null)
                {
                    var conflictingIntent = await db.PaymentTransactions.AsNoTracking().AnyAsync(
                        item => item.Id != paymentTransaction.Id
                            && item.Provider == PaymentProviderNames.Stripe
                            && item.ProviderPaymentIntentId == providerEvent.PaymentIntentId,
                        cancellationToken);
                    if (conflictingIntent)
                    {
                        return "Stripe PaymentIntentId is already bound to another payment transaction.";
                    }

                    bindPaymentIntent = true;
                }
            }

            if (bindSession)
            {
                paymentTransaction.ProviderSessionId = providerEvent.SessionId;
            }

            if (bindPaymentIntent)
            {
                paymentTransaction.ProviderPaymentIntentId = providerEvent.PaymentIntentId;
            }

            paymentTransaction.UpdatedOn = DateTime.UtcNow;
            return null;
        }

        private static PaymentTarget ResolveTarget(StripeWebhookEventData providerEvent, long expectedAmountMinor)
        {
            if (string.Equals(providerEvent.EventType, CheckoutCompleted, StringComparison.Ordinal))
            {
                if (string.Equals(providerEvent.PaymentStatus, "paid", StringComparison.OrdinalIgnoreCase))
                {
                    return RequirePaidMoney(providerEvent, PaymentTransactionStatus.Paid);
                }

                if (string.Equals(
                    providerEvent.PaymentStatus,
                    "no_payment_required",
                    StringComparison.OrdinalIgnoreCase))
                {
                    return expectedAmountMinor == 0
                        ? RequirePaidMoney(providerEvent, PaymentTransactionStatus.Paid)
                        : PaymentTarget.Rejected(
                            "no_payment_required cannot pay a non-zero payment transaction.");
                }

                return PaymentTarget.Ignored(
                    $"checkout.session.completed is not paid (payment_status={providerEvent.PaymentStatus ?? "missing"}).");
            }

            if (string.Equals(providerEvent.EventType, CheckoutAsyncPaymentSucceeded, StringComparison.Ordinal))
            {
                if (string.Equals(
                    providerEvent.PaymentStatus,
                    "no_payment_required",
                    StringComparison.OrdinalIgnoreCase)
                    && expectedAmountMinor != 0)
                {
                    return PaymentTarget.Rejected(
                        "no_payment_required cannot pay a non-zero payment transaction.");
                }

                return RequirePaidMoney(providerEvent, PaymentTransactionStatus.Paid);
            }

            if (string.Equals(providerEvent.EventType, CheckoutAsyncPaymentFailed, StringComparison.Ordinal))
            {
                return PaymentTarget.Transition(PaymentTransactionStatus.Failed);
            }

            return string.Equals(providerEvent.EventType, CheckoutExpired, StringComparison.Ordinal)
                ? PaymentTarget.Transition(PaymentTransactionStatus.Cancelled)
                : PaymentTarget.Ignored("The signed Stripe event type is not handled.");
        }

        private static PaymentTarget RequirePaidMoney(
            StripeWebhookEventData providerEvent,
            PaymentTransactionStatus status) =>
            !providerEvent.AmountTotal.HasValue || string.IsNullOrWhiteSpace(providerEvent.Currency)
                ? PaymentTarget.Rejected("A paid Stripe event must contain AmountTotal and Currency.")
                : PaymentTarget.Transition(status);

        private static void ApplyPaymentStatus(
            PaymentTransaction paymentTransaction,
            PaymentTransactionStatus status)
        {
            var now = DateTime.UtcNow;
            paymentTransaction.Status = status;
            paymentTransaction.UpdatedOn = now;
            paymentTransaction.PaidOn = status == PaymentTransactionStatus.Paid ? now : null;
            paymentTransaction.FailedOn = status == PaymentTransactionStatus.Failed ? now : null;
            paymentTransaction.CancelledOn = status == PaymentTransactionStatus.Cancelled ? now : null;
        }

        private async Task<StripePaymentReconciliationOutcome> RejectAsync(
            AppDbContext db,
            Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction,
            PaymentProviderEvent ledger,
            StripeWebhookEventData providerEvent,
            string reason,
            bool requiresAttention,
            CancellationToken cancellationToken)
        {
            if (requiresAttention)
            {
                // Recorded durably and acknowledged; order and stock are left exactly as they are.
                var details = TruncateFailureReason($"{reason} {DescribeProviderIdentity(providerEvent)}");
                CompleteLedger(ledger, PaymentProviderEventOutcome.RequiresAttention, details);
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                _logger.LogError(
                    "Stripe event {StripeEventId} ({StripeEventType}) requires operator attention: session {StripeSessionId}, payment intent {StripePaymentIntentId}, order {OrderId}, transaction {PaymentTransactionId}: {FailureReason}",
                    providerEvent.EventId,
                    providerEvent.EventType,
                    providerEvent.SessionId,
                    providerEvent.PaymentIntentId,
                    ledger.OrderId,
                    ledger.PaymentTransactionId,
                    details);
                return StripePaymentReconciliationOutcome.RequiresAttention;
            }

            CompleteLedger(ledger, PaymentProviderEventOutcome.Rejected, reason);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            _logger.LogWarning(
                "Rejected Stripe event {StripeEventId} for transaction {PaymentTransactionId} and order {OrderId}: {Reason}",
                providerEvent.EventId,
                ledger.PaymentTransactionId,
                ledger.OrderId,
                reason);
            return StripePaymentReconciliationOutcome.Rejected;
        }

        /// <summary>
        /// Everything an operator needs to find the payment in the Stripe Dashboard, including
        /// metadata ids that may not exist locally (those are never written to the FK columns).
        /// </summary>
        private static string DescribeProviderIdentity(StripeWebhookEventData providerEvent) =>
            $"[Stripe session={providerEvent.SessionId ?? "none"}; payment_intent={providerEvent.PaymentIntentId ?? "none"}; "
            + $"metadata order_id={providerEvent.OrderId?.ToString("D") ?? "none"}; "
            + $"metadata payment_transaction_id={providerEvent.PaymentTransactionId?.ToString("D") ?? "none"}; "
            + $"client_reference_id={providerEvent.ClientReferenceId ?? "none"}; "
            + $"amount={providerEvent.AmountTotal?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"} {providerEvent.Currency ?? string.Empty}]";

        private static string TruncateFailureReason(string value) =>
            value.Length <= FailureReasonMaxLength ? value : value[..(FailureReasonMaxLength - 3)] + "...";

        private static void CompleteLedger(
            PaymentProviderEvent ledger,
            PaymentProviderEventOutcome outcome,
            string? reason)
        {
            ledger.ProcessingOutcome = outcome;
            ledger.FailureReason = reason;
            ledger.ProcessedOn = DateTime.UtcNow;
        }

        private sealed record PaymentTarget(
            PaymentTransactionStatus? Status,
            string? RejectionReason,
            string? IgnoreReason)
        {
            public static PaymentTarget Transition(PaymentTransactionStatus status) => new(status, null, null);

            public static PaymentTarget Rejected(string reason) => new(null, reason, null);

            public static PaymentTarget Ignored(string reason) => new(null, null, reason);
        }
    }
}
