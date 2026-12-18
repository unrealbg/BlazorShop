namespace BlazorShop.Infrastructure.Services
{
    using System.Buffers.Binary;
    using System.Collections.Concurrent;
    using System.Security.Cryptography;
    using System.Text;

    using BlazorShop.Application.Options;
    using BlazorShop.Application.Services.Contracts.Demo;
    using BlazorShop.Application.Services.Contracts.Payment;
    using BlazorShop.Domain.Entities.Payment;
    using BlazorShop.Infrastructure.Data;

    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;

    using Npgsql;

    public interface IStripeCheckoutSweeper
    {
        Task<StripeCheckoutSweepResult> SweepOnceAsync(CancellationToken cancellationToken = default);
    }

    public enum StripeCheckoutSweepStatus
    {
        Completed,
        SweeperDisabled,
        StripeDisabled,
        DemoContext,
        LockNotAcquired,
    }

    public sealed record StripeCheckoutSweepResult(
        StripeCheckoutSweepStatus Status,
        IReadOnlyList<StripeOrderReconciliationResult> Results,
        int AwaitingManualReview = 0)
    {
        public static StripeCheckoutSweepResult Skipped(StripeCheckoutSweepStatus status) => new(status, []);
    }

    /// <summary>
    /// One tick of the abandoned Stripe checkout sweep. One API instance at a time sweeps (a
    /// session-level advisory lock on a dedicated connection); each eligible checkout is settled
    /// by <see cref="IStripeOrderReconciler"/>, which never releases stock without Stripe's
    /// confirmation. It reads and writes only the public tables: it refuses to run in a demo
    /// request context, and the worker runs outside any request.
    /// </summary>
    public sealed class StripeCheckoutSweeper : IStripeCheckoutSweeper
    {
        public const string LockName = "blazorshop:stripe-checkout-sweeper";

        public static readonly long LockKey = BinaryPrimitives.ReadInt64BigEndian(
            SHA256.HashData(Encoding.UTF8.GetBytes(LockName)));

        /// <summary>Stripe's default lifetime, which applies to version 2 snapshots with no expiry.</summary>
        public static readonly TimeSpan DefaultStripeSessionLifetime = TimeSpan.FromHours(24);

        internal const int CandidatePageSize = 100;

        internal const int MaxCandidatesScannedPerTick = 2000;

        private readonly IDbContextFactory<AppDbContext> _contextFactory;
        private readonly IStripeOrderReconciler _reconciler;
        private readonly StripeOptions _stripeOptions;
        private readonly StripeCheckoutSweeperOptions _options;
        private readonly StripeCheckoutSweepState _state;
        private readonly IDemoRequestContext? _demoRequestContext;
        private readonly TimeProvider _timeProvider;
        private readonly ILogger<StripeCheckoutSweeper> _logger;

        public StripeCheckoutSweeper(
            IDbContextFactory<AppDbContext> contextFactory,
            IStripeOrderReconciler reconciler,
            IOptions<StripeOptions> stripeOptions,
            IOptions<StripeCheckoutSweeperOptions> options,
            StripeCheckoutSweepState state,
            TimeProvider timeProvider,
            ILogger<StripeCheckoutSweeper> logger,
            IDemoRequestContext? demoRequestContext = null)
        {
            _contextFactory = contextFactory;
            _reconciler = reconciler;
            _stripeOptions = stripeOptions.Value;
            _options = options.Value;
            _state = state;
            _timeProvider = timeProvider;
            _logger = logger;
            _demoRequestContext = demoRequestContext;
        }

        /// <summary>
        /// Exact eligibility from the persisted snapshot: a version 3 checkout once its own expiry
        /// plus grace has passed, otherwise (version 2 or no snapshot) once Stripe's default 24h
        /// lifetime plus grace has passed since the payment transaction was created.
        /// </summary>
        public static bool IsEligible(
            DateTime nowUtc,
            DateTime transactionCreatedOnUtc,
            DateTime? sessionExpiresAtUtc,
            TimeSpan grace) =>
            nowUtc > EligibleFromUtc(transactionCreatedOnUtc, sessionExpiresAtUtc, grace);

        public static DateTime EligibleFromUtc(
            DateTime transactionCreatedOnUtc,
            DateTime? sessionExpiresAtUtc,
            TimeSpan grace) =>
            (sessionExpiresAtUtc ?? transactionCreatedOnUtc + DefaultStripeSessionLifetime) + grace;

        /// <summary>
        /// SQL pre-filter: no Stripe session can expire sooner than the minimum configurable
        /// lifetime, so nothing younger than that plus grace is ever eligible, whatever the setting.
        /// </summary>
        public static DateTime CandidateCutoffUtc(DateTime nowUtc, TimeSpan grace) =>
            nowUtc - TimeSpan.FromMinutes(StripeOptions.MinCheckoutSessionLifetimeMinutes) - grace;

        public async Task<StripeCheckoutSweepResult> SweepOnceAsync(CancellationToken cancellationToken = default)
        {
            if (!_options.Enabled)
            {
                return StripeCheckoutSweepResult.Skipped(StripeCheckoutSweepStatus.SweeperDisabled);
            }

            if (!_stripeOptions.Enabled)
            {
                return StripeCheckoutSweepResult.Skipped(StripeCheckoutSweepStatus.StripeDisabled);
            }

            if (_demoRequestContext?.IsDemo == true)
            {
                return StripeCheckoutSweepResult.Skipped(StripeCheckoutSweepStatus.DemoContext);
            }

            await using var lockConnection = await OpenLockConnectionAsync(cancellationToken);
            if (!await TryAcquireLockAsync(lockConnection, cancellationToken))
            {
                return StripeCheckoutSweepResult.Skipped(StripeCheckoutSweepStatus.LockNotAcquired);
            }

            try
            {
                return await SweepUnderLockAsync(cancellationToken);
            }
            finally
            {
                await ReleaseLockAsync(lockConnection);
            }
        }

        private async Task<StripeCheckoutSweepResult> SweepUnderLockAsync(CancellationToken cancellationToken)
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var grace = TimeSpan.FromMinutes(_options.GraceMinutes);
            var cutoff = CandidateCutoffUtc(now, grace);
            _state.PruneExpired(now);

            var eligible = await FindEligibleAsync(now, grace, cutoff, cancellationToken);
            var results = new List<StripeOrderReconciliationResult>(eligible.Count);
            foreach (var candidate in eligible)
            {
                cancellationToken.ThrowIfCancellationRequested();
                StripeOrderReconciliationResult result;
                try
                {
                    result = await _reconciler.ReconcileAsync(candidate.OrderId, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    _logger.LogWarning(
                        exception,
                        "Stripe checkout sweep failed for order {OrderId}; it will be retried later.",
                        candidate.OrderId);
                    result = new StripeOrderReconciliationResult(
                        StripeOrderReconciliationOutcome.Unresolved,
                        candidate.OrderId,
                        candidate.PaymentTransactionId,
                        PaymentTransactionStatus.Pending,
                        "The reconciliation attempt failed.");
                }

                results.Add(result);
                var retryAfter = StripeCheckoutSweepState.RetryDelayFor(result.Outcome);
                if (retryAfter is { } delay)
                {
                    // Keeps a stuck or unreachable checkout out of the next ticks so it cannot
                    // occupy the front of every batch.
                    _state.Defer(candidate.PaymentTransactionId, now + delay);
                }
            }

            var awaitingManualReview = await CountMissingProviderSessionAsync(cutoff, cancellationToken);
            if (_state.ShouldWarnAboutMissingProviderSessions(awaitingManualReview, now))
            {
                _logger.LogWarning(
                    "Stripe checkout sweeper: {Count} pending card checkouts have no Stripe session id and keep their stock reserved until reviewed manually.",
                    awaitingManualReview);
            }

            return new StripeCheckoutSweepResult(StripeCheckoutSweepStatus.Completed, results, awaitingManualReview);
        }

        private async Task<IReadOnlyList<SweepCandidate>> FindEligibleAsync(
            DateTime now,
            TimeSpan grace,
            DateTime cutoff,
            CancellationToken cancellationToken)
        {
            var deferred = _state.DeferredTransactionIds(now);
            var eligible = new List<SweepCandidate>(_options.BatchSize);
            await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);

            // Paged so that checkouts not yet eligible (version 2 snapshots inside Stripe's
            // default 24h) cannot fill the batch ahead of eligible ones.
            for (var scanned = 0; scanned < MaxCandidatesScannedPerTick && eligible.Count < _options.BatchSize;)
            {
                var page = await db.PaymentTransactions
                    .AsNoTracking()
                    .Where(transaction => transaction.Provider == PaymentProviderNames.Stripe
                        && transaction.Status == PaymentTransactionStatus.Pending
                        && transaction.ProviderSessionId != null
                        && transaction.CreatedOn <= cutoff
                        && transaction.Order!.PaymentStatus == OrderPaymentStatus.Pending
                        && !deferred.Contains(transaction.Id))
                    .OrderBy(transaction => transaction.CreatedOn)
                    .ThenBy(transaction => transaction.Id)
                    .Skip(scanned)
                    .Take(CandidatePageSize)
                    .Select(transaction => new
                    {
                        transaction.Id,
                        transaction.OrderId,
                        transaction.CreatedOn,
                        Snapshot = db.CheckoutIdempotencyRecords
                            .Where(record => record.OrderId == transaction.OrderId
                                && record.ProviderInitializationJson != null)
                            .Select(record => record.ProviderInitializationJson)
                            .FirstOrDefault(),
                    })
                    .ToListAsync(cancellationToken);
                scanned += page.Count;
                foreach (var row in page)
                {
                    var expiresAt = StripeOrderReconciler.TryDeserializeInitialization(row.Snapshot)?.ExpiresAtUtc;
                    if (IsEligible(now, row.CreatedOn, expiresAt, grace))
                    {
                        eligible.Add(new SweepCandidate(row.Id, row.OrderId));
                        if (eligible.Count == _options.BatchSize)
                        {
                            break;
                        }
                    }
                }

                if (page.Count < CandidatePageSize)
                {
                    break;
                }
            }

            return eligible;
        }

        private async Task<int> CountMissingProviderSessionAsync(DateTime cutoff, CancellationToken cancellationToken)
        {
            await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken);
            return await db.PaymentTransactions
                .AsNoTracking()
                .CountAsync(
                    transaction => transaction.Provider == PaymentProviderNames.Stripe
                        && transaction.Status == PaymentTransactionStatus.Pending
                        && transaction.ProviderSessionId == null
                        && transaction.CreatedOn <= cutoff
                        && transaction.Order!.PaymentStatus == OrderPaymentStatus.Pending,
                    cancellationToken);
        }

        private async Task<NpgsqlConnection> OpenLockConnectionAsync(CancellationToken cancellationToken)
        {
            string connectionString;
            await using (var db = await _contextFactory.CreateDbContextAsync(cancellationToken))
            {
                connectionString = db.Database.GetConnectionString()
                    ?? throw new InvalidOperationException("The database connection string is not configured.");
            }

            // Unpooled: the session-level lock lives exactly as long as this physical connection,
            // so it can never outlive the tick on a connection handed back to a pool.
            var builder = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false };
            var connection = new NpgsqlConnection(builder.ConnectionString);
            try
            {
                await connection.OpenAsync(cancellationToken);
                return connection;
            }
            catch
            {
                await connection.DisposeAsync();
                throw;
            }
        }

        private static async Task<bool> TryAcquireLockAsync(
            NpgsqlConnection connection,
            CancellationToken cancellationToken)
        {
            await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock(@key)", connection);
            command.Parameters.AddWithValue("key", LockKey);
            return await command.ExecuteScalarAsync(cancellationToken) is true;
        }

        private async Task ReleaseLockAsync(NpgsqlConnection connection)
        {
            try
            {
                await using var command = new NpgsqlCommand("SELECT pg_advisory_unlock(@key)", connection);
                command.Parameters.AddWithValue("key", LockKey);
                await command.ExecuteScalarAsync(CancellationToken.None);
            }
            catch (Exception exception)
            {
                // Closing the unpooled connection ends the session, which releases the lock anyway.
                _logger.LogWarning(exception, "Stripe checkout sweeper could not release its advisory lock explicitly.");
            }
        }

        private sealed record SweepCandidate(Guid PaymentTransactionId, Guid OrderId);
    }

    /// <summary>
    /// Process-wide sweep memory: per-transaction retry back-off and the throttle for the
    /// manual-review warning. Bounded, and pruned on every tick.
    /// </summary>
    public sealed class StripeCheckoutSweepState
    {
        public const int MaxDeferredTransactions = 10_000;

        public static readonly TimeSpan RetryBackoff = TimeSpan.FromMinutes(5);

        public static readonly TimeSpan ManualReviewBackoff = TimeSpan.FromHours(1);

        public static readonly TimeSpan MissingProviderSessionWarningInterval = TimeSpan.FromMinutes(15);

        private readonly ConcurrentDictionary<Guid, DateTime> _deferredUntil = new();
        private readonly object _warningGate = new();
        private int _lastWarnedCount;
        private DateTime? _lastWarnedAtUtc;

        public int DeferredCount => _deferredUntil.Count;

        /// <summary>How long an outcome keeps a transaction out of the sweep; null when it left the pending set.</summary>
        public static TimeSpan? RetryDelayFor(StripeOrderReconciliationOutcome outcome) => outcome switch
        {
            StripeOrderReconciliationOutcome.ReconciledPaid
                or StripeOrderReconciliationOutcome.ReconciledCancelled
                or StripeOrderReconciliationOutcome.AlreadyTerminal => null,
            StripeOrderReconciliationOutcome.MissingProviderSession
                or StripeOrderReconciliationOutcome.MissingInitializationSnapshot
                or StripeOrderReconciliationOutcome.NotFound => ManualReviewBackoff,
            _ => RetryBackoff,
        };

        public void Defer(Guid paymentTransactionId, DateTime untilUtc)
        {
            if (_deferredUntil.Count >= MaxDeferredTransactions && !_deferredUntil.ContainsKey(paymentTransactionId))
            {
                // Full: make room by dropping the entry due soonest. Dropping one only means it is
                // retried earlier, never that its stock is released without Stripe.
                var soonest = _deferredUntil.OrderBy(entry => entry.Value).FirstOrDefault();
                _deferredUntil.TryRemove(soonest.Key, out _);
            }

            _deferredUntil[paymentTransactionId] = untilUtc;
        }

        public void PruneExpired(DateTime nowUtc)
        {
            foreach (var entry in _deferredUntil)
            {
                if (entry.Value <= nowUtc)
                {
                    _deferredUntil.TryRemove(entry);
                }
            }
        }

        public Guid[] DeferredTransactionIds(DateTime nowUtc) =>
            _deferredUntil.Where(entry => entry.Value > nowUtc).Select(entry => entry.Key).ToArray();

        /// <summary>Warn when the count changes, otherwise at most once per interval.</summary>
        public bool ShouldWarnAboutMissingProviderSessions(int count, DateTime nowUtc)
        {
            lock (_warningGate)
            {
                if (count <= 0)
                {
                    _lastWarnedCount = 0;
                    _lastWarnedAtUtc = null;
                    return false;
                }

                if (count == _lastWarnedCount
                    && _lastWarnedAtUtc is { } lastWarnedAt
                    && nowUtc - lastWarnedAt < MissingProviderSessionWarningInterval)
                {
                    return false;
                }

                _lastWarnedCount = count;
                _lastWarnedAtUtc = nowUtc;
                return true;
            }
        }
    }
}
