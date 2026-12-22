namespace BlazorShop.Infrastructure.Services
{
    using System.Text.Json;

    using BlazorShop.Application.DTOs.Payment;
    using BlazorShop.Application.Options;
    using BlazorShop.Application.Services.Contracts.Demo;
    using BlazorShop.Application.Services.Contracts.Payment;
    using BlazorShop.Domain.Entities.Payment;
    using BlazorShop.Infrastructure.Data;

    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;

    /// <summary>
    /// Settles a pending Stripe order from Stripe's own session state. Stripe is called with no
    /// database transaction open; the confirmed outcome is then applied by
    /// <see cref="IStripePaymentStateTransitionService"/>, which locks the payment transaction,
    /// order, reservations and stock and requires the transaction to still be pending, so a
    /// racing webhook, checkout retry or second reconciler can apply it only once.
    /// </summary>
    public sealed class StripeOrderReconciler : IStripeOrderReconciler
    {
        private static readonly TimeSpan StripeRecoveryTimeout = TimeSpan.FromSeconds(15);

        private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

        private readonly IDbContextFactory<AppDbContext> _contextFactory;
        private readonly IPaymentService _paymentService;
        private readonly IPaymentTransactionStore _paymentTransactionStore;
        private readonly IStripePaymentStateTransitionService _transitionService;
        private readonly StripeOptions _stripeOptions;
        private readonly IDemoRequestContext _demoRequestContext;
        private readonly ILogger<StripeOrderReconciler> _logger;

        public StripeOrderReconciler(
            IDbContextFactory<AppDbContext> contextFactory,
            IPaymentService paymentService,
            IPaymentTransactionStore paymentTransactionStore,
            IStripePaymentStateTransitionService transitionService,
            IOptions<StripeOptions> stripeOptions,
            IDemoRequestContext demoRequestContext,
            ILogger<StripeOrderReconciler> logger)
        {
            _contextFactory = contextFactory;
            _paymentService = paymentService;
            _paymentTransactionStore = paymentTransactionStore;
            _transitionService = transitionService;
            _stripeOptions = stripeOptions.Value;
            _demoRequestContext = demoRequestContext;
            _logger = logger;
        }

        public async Task<StripeOrderReconciliationResult> ReconcileAsync(
            Guid orderId,
            CancellationToken cancellationToken = default)
        {
            if (orderId == Guid.Empty)
            {
                return new StripeOrderReconciliationResult(
                    StripeOrderReconciliationOutcome.NotFound,
                    orderId,
                    Reason: "A valid order is required.");
            }

            var (paymentTransaction, snapshots) = await LoadAsync(orderId, cancellationToken);
            if (paymentTransaction is null)
            {
                return new StripeOrderReconciliationResult(
                    StripeOrderReconciliationOutcome.NotFound,
                    orderId,
                    Reason: "The order has no Stripe payment transaction.");
            }

            if (paymentTransaction.Status != PaymentTransactionStatus.Pending)
            {
                return Result(StripeOrderReconciliationOutcome.AlreadyTerminal, paymentTransaction);
            }

            // A demo workspace treats card payments as disabled, whatever the store configuration.
            if (!_stripeOptions.Enabled || _demoRequestContext.IsDemo)
            {
                return Result(
                    StripeOrderReconciliationOutcome.StripeDisabled,
                    paymentTransaction,
                    "Card payments are disabled, so Stripe cannot be asked.");
            }

            if (paymentTransaction.Order?.PaymentStatus != OrderPaymentStatus.Pending)
            {
                return Unresolved(
                    paymentTransaction,
                    "The Stripe transaction is pending but its order is no longer awaiting payment.");
            }

            var providerSessionId = paymentTransaction.ProviderSessionId;
            if (string.IsNullOrWhiteSpace(providerSessionId))
            {
                return Result(
                    StripeOrderReconciliationOutcome.MissingProviderSession,
                    paymentTransaction,
                    "No Stripe session id was recorded for this checkout; it needs manual review.");
            }

            if (snapshots.Count == 0)
            {
                return Result(
                    StripeOrderReconciliationOutcome.MissingInitializationSnapshot,
                    paymentTransaction,
                    "The persisted Stripe checkout snapshot is missing; it needs manual review.");
            }

            var initialization = snapshots.Count == 1
                ? TryDeserializeInitialization(snapshots[0])
                : null;
            if (initialization is null
                || initialization.OrderId != orderId
                || initialization.PaymentTransactionId != paymentTransaction.Id)
            {
                return Unresolved(
                    paymentTransaction,
                    "The persisted Stripe checkout snapshot is ambiguous, invalid or belongs to another transaction.");
            }

            var recovery = await RecoverAsync(
                paymentTransaction,
                initialization,
                providerSessionId,
                cancellationToken);
            switch (recovery.Outcome)
            {
                case StripePaymentRecoveryOutcome.Open:
                    // RecoverAsync already asked Stripe to expire the open session and re-read it;
                    // Open means the expiry did not take effect, so nothing is released.
                    _logger.LogInformation(
                        "Stripe session for order {OrderId} is still open after the expiry attempt; inventory stays reserved.",
                        orderId);
                    return Result(
                        StripeOrderReconciliationOutcome.StillOpen,
                        paymentTransaction,
                        recovery.Reason ?? "The Stripe session remains open and payable.");
                case StripePaymentRecoveryOutcome.Paid:
                case StripePaymentRecoveryOutcome.Expired:
                    return await ApplyConfirmedOutcomeAsync(
                        paymentTransaction,
                        providerSessionId,
                        recovery,
                        cancellationToken);
                default:
                    return Unresolved(
                        paymentTransaction,
                        recovery.Reason ?? "Stripe has not confirmed a safe terminal payment outcome.");
            }
        }

        /// <summary>
        /// Reads a persisted Stripe initialization snapshot, or returns null when it is absent or
        /// unreadable. Shared with the sweeper, which needs only its expiry.
        /// </summary>
        public static StripeCheckoutInitialization? TryDeserializeInitialization(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            try
            {
                return JsonSerializer.Deserialize<StripeCheckoutInitialization>(json, SerializerOptions);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private async Task<(PaymentTransaction? Transaction, IReadOnlyList<string> Snapshots)> LoadAsync(
            Guid orderId,
            CancellationToken cancellationToken)
        {
            await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
            var paymentTransaction = await db.PaymentTransactions
                .AsNoTracking()
                .Include(transaction => transaction.Order)
                .SingleOrDefaultAsync(
                    transaction => transaction.OrderId == orderId
                        && transaction.Provider == PaymentProviderNames.Stripe,
                    cancellationToken);
            if (paymentTransaction is null)
            {
                return (null, []);
            }

            // One checkout record owns each order; two would be a contradiction, read as ambiguous.
            var snapshots = await db.CheckoutIdempotencyRecords
                .AsNoTracking()
                .Where(record => record.OrderId == orderId && record.ProviderInitializationJson != null)
                .Select(record => record.ProviderInitializationJson!)
                .Take(2)
                .ToListAsync(cancellationToken);
            return (paymentTransaction, snapshots);
        }

        private async Task<StripePaymentRecoveryResult> RecoverAsync(
            PaymentTransaction paymentTransaction,
            StripeCheckoutInitialization initialization,
            string providerSessionId,
            CancellationToken cancellationToken)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(StripeRecoveryTimeout);
            try
            {
                return await _paymentService.RecoverAsync(
                    new StripePaymentRecoveryRequest(
                        initialization,
                        providerSessionId,
                        paymentTransaction.ProviderPaymentIntentId),
                    timeout.Token);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                return new StripePaymentRecoveryResult(
                    StripePaymentRecoveryOutcome.Unresolved,
                    Reason: "The Stripe lookup timed out.");
            }
            catch (Exception exception)
            {
                _logger.LogWarning(
                    exception,
                    "Stripe lookup for order {OrderId} failed; inventory stays reserved.",
                    paymentTransaction.OrderId);
                return new StripePaymentRecoveryResult(
                    StripePaymentRecoveryOutcome.Unresolved,
                    Reason: "The Stripe lookup failed.");
            }
        }

        private async Task<StripeOrderReconciliationResult> ApplyConfirmedOutcomeAsync(
            PaymentTransaction paymentTransaction,
            string providerSessionId,
            StripePaymentRecoveryResult recovery,
            CancellationToken cancellationToken)
        {
            var targetStatus = recovery.Outcome == StripePaymentRecoveryOutcome.Paid
                ? PaymentTransactionStatus.Paid
                : PaymentTransactionStatus.Cancelled;
            try
            {
                // Bind the payment intent Stripe reported, as the checkout recovery path does, so
                // a later webhook for this session still matches the local transaction.
                var identity = await _paymentTransactionStore.PersistProviderIdentityAsync(
                    paymentTransaction.Id,
                    providerSessionId,
                    recovery.ProviderPaymentIntentId,
                    cancellationToken);
                if (identity.Outcome is not (PaymentProviderIdentityPersistenceOutcome.Persisted
                    or PaymentProviderIdentityPersistenceOutcome.AlreadyPersisted))
                {
                    return Unresolved(
                        paymentTransaction,
                        "The Stripe session identity contradicted the local payment transaction.");
                }

                if (identity.PaymentStatus is { } boundStatus && boundStatus != PaymentTransactionStatus.Pending)
                {
                    return Result(
                        StripeOrderReconciliationOutcome.AlreadyTerminal,
                        paymentTransaction,
                        paymentStatus: boundStatus);
                }

                var transition = await _transitionService.TransitionAsync(
                    paymentTransaction.Id,
                    targetStatus,
                    cancellationToken);
                if (transition.Outcome == StripePaymentStateTransitionOutcome.Applied)
                {
                    _logger.LogInformation(
                        "Stripe confirmed order {OrderId} as {PaymentStatus}; the order was settled by reconciliation.",
                        paymentTransaction.OrderId,
                        transition.PaymentStatus);
                    return Result(
                        transition.PaymentStatus == PaymentTransactionStatus.Paid
                            ? StripeOrderReconciliationOutcome.ReconciledPaid
                            : StripeOrderReconciliationOutcome.ReconciledCancelled,
                        paymentTransaction,
                        paymentStatus: transition.PaymentStatus);
                }

                if (transition.Outcome == StripePaymentStateTransitionOutcome.AlreadyTerminal)
                {
                    return Result(
                        StripeOrderReconciliationOutcome.AlreadyTerminal,
                        paymentTransaction,
                        paymentStatus: transition.PaymentStatus);
                }

                return Unresolved(
                    paymentTransaction,
                    transition.ErrorMessage ?? "The confirmed Stripe outcome could not be applied locally.");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                // The transition is atomic: either it committed (a retry then sees a terminal
                // transaction) or nothing changed and the stock is still reserved.
                _logger.LogWarning(
                    exception,
                    "Applying the confirmed Stripe outcome for order {OrderId} failed; it will be retried.",
                    paymentTransaction.OrderId);
                return Unresolved(paymentTransaction, "The confirmed Stripe outcome could not be applied locally.");
            }
        }

        private StripeOrderReconciliationResult Unresolved(PaymentTransaction paymentTransaction, string reason)
        {
            _logger.LogWarning(
                "Stripe order {OrderId} could not be reconciled; inventory stays reserved: {Reason}",
                paymentTransaction.OrderId,
                reason);
            return Result(StripeOrderReconciliationOutcome.Unresolved, paymentTransaction, reason);
        }

        private static StripeOrderReconciliationResult Result(
            StripeOrderReconciliationOutcome outcome,
            PaymentTransaction paymentTransaction,
            string? reason = null,
            PaymentTransactionStatus? paymentStatus = null) =>
            new(
                outcome,
                paymentTransaction.OrderId,
                paymentTransaction.Id,
                paymentStatus ?? paymentTransaction.Status,
                reason);
    }
}
