namespace BlazorShop.Tests.Infrastructure.Services
{
    using System.Buffers.Binary;
    using System.Security.Cryptography;
    using System.Text;

    using BlazorShop.Application.Options;
    using BlazorShop.Application.Services.Contracts.Demo;
    using BlazorShop.Application.Services.Contracts.Payment;
    using BlazorShop.Infrastructure;
    using BlazorShop.Infrastructure.Data;
    using BlazorShop.Infrastructure.Services;

    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Hosting;
    using Microsoft.Extensions.Logging.Abstractions;
    using Microsoft.Extensions.Options;

    using Moq;

    using Xunit;

    public sealed class StripeCheckoutSweeperTests
    {
        private static readonly DateTime Now = new(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
        private static readonly TimeSpan Grace = TimeSpan.FromMinutes(10);

        [Fact]
        public void Options_DefaultToEnabled60Seconds20PerBatch10MinutesGrace()
        {
            using var provider = CreateInfrastructureProvider();

            var options = provider.GetRequiredService<IOptions<StripeCheckoutSweeperOptions>>().Value;
            Assert.True(options.Enabled);
            Assert.Equal(60, options.PollSeconds);
            Assert.Equal(20, options.BatchSize);
            Assert.Equal(10, options.GraceMinutes);
        }

        [Theory]
        [InlineData("PollSeconds", "1")]
        [InlineData("BatchSize", "200")]
        [InlineData("GraceMinutes", "0")]
        [InlineData("GraceMinutes", "1440")]
        public void Options_AcceptTheirBounds(string key, string value)
        {
            using var provider = CreateInfrastructureProvider((key, value));

            Assert.NotNull(provider.GetRequiredService<IOptions<StripeCheckoutSweeperOptions>>().Value);
        }

        [Theory]
        [InlineData("PollSeconds", "0", "StripeCheckoutSweeper:PollSeconds must be between 1 and 3600.")]
        [InlineData("PollSeconds", "3601", "StripeCheckoutSweeper:PollSeconds must be between 1 and 3600.")]
        [InlineData("BatchSize", "0", "StripeCheckoutSweeper:BatchSize must be between 1 and 200.")]
        [InlineData("BatchSize", "201", "StripeCheckoutSweeper:BatchSize must be between 1 and 200.")]
        [InlineData("GraceMinutes", "-1", "StripeCheckoutSweeper:GraceMinutes must be between 0 and 1440.")]
        [InlineData("GraceMinutes", "1441", "StripeCheckoutSweeper:GraceMinutes must be between 0 and 1440.")]
        public void Options_OutsideTheirBounds_FailValidation(string key, string value, string message)
        {
            using var provider = CreateInfrastructureProvider((key, value));

            var exception = Assert.Throws<OptionsValidationException>(
                () => provider.GetRequiredService<IOptions<StripeCheckoutSweeperOptions>>().Value);
            Assert.Contains(message, exception.Failures);
        }

        [Fact]
        public void Infrastructure_RegistersTheSweeperWorkerAndItsServices()
        {
            var services = CreateInfrastructureServices();

            Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(IHostedService)
                && descriptor.ImplementationType == typeof(StripeCheckoutSweeperWorker));
            AssertRegistered(services, typeof(IStripeCheckoutSweeper), typeof(StripeCheckoutSweeper), ServiceLifetime.Scoped);
            AssertRegistered(services, typeof(IStripeOrderReconciler), typeof(StripeOrderReconciler), ServiceLifetime.Scoped);
            AssertRegistered(services, typeof(StripeCheckoutSweepState), typeof(StripeCheckoutSweepState), ServiceLifetime.Singleton);
        }

        [Fact]
        public void Version3Snapshot_IsEligibleOnlyAfterItsOwnExpiryPlusGrace()
        {
            var createdOn = Now.AddHours(-2);
            var expiresAt = Now.AddMinutes(-10);

            Assert.False(StripeCheckoutSweeper.IsEligible(Now, createdOn, expiresAt, Grace));
            Assert.True(StripeCheckoutSweeper.IsEligible(Now.AddTicks(1), createdOn, expiresAt, Grace));
            Assert.False(StripeCheckoutSweeper.IsEligible(Now, createdOn, Now.AddMinutes(5), Grace));
        }

        [Fact]
        public void Version2Snapshot_UsesStripesDefault24HoursPlusGrace()
        {
            Assert.False(StripeCheckoutSweeper.IsEligible(Now, Now.AddHours(-2), null, Grace));
            Assert.False(StripeCheckoutSweeper.IsEligible(Now, Now.AddHours(-24), null, Grace));
            Assert.False(StripeCheckoutSweeper.IsEligible(Now, Now.AddHours(-24) - Grace, null, Grace));
            Assert.True(StripeCheckoutSweeper.IsEligible(Now, Now.AddHours(-24) - Grace - TimeSpan.FromSeconds(1), null, Grace));
        }

        [Fact]
        public void CandidateCutoff_UsesTheMinimumStripeLifetimeRegardlessOfConfiguration()
        {
            Assert.Equal(Now.AddMinutes(-41), StripeCheckoutSweeper.CandidateCutoffUtc(Now, Grace));
            Assert.Equal(Now.AddMinutes(-31), StripeCheckoutSweeper.CandidateCutoffUtc(Now, TimeSpan.Zero));
        }

        [Fact]
        public void LockKey_IsTheFirst8BytesOfTheSha256OfItsName()
        {
            var expected = BinaryPrimitives.ReadInt64BigEndian(
                SHA256.HashData(Encoding.UTF8.GetBytes("blazorshop:stripe-checkout-sweeper")));

            Assert.Equal(expected, StripeCheckoutSweeper.LockKey);
            Assert.NotEqual(
                InventoryReservationService.OpenStripeCheckoutLockKey(string.Empty, string.Empty),
                StripeCheckoutSweeper.LockKey);
        }

        [Theory]
        [InlineData(StripeOrderReconciliationOutcome.ReconciledPaid, null)]
        [InlineData(StripeOrderReconciliationOutcome.ReconciledCancelled, null)]
        [InlineData(StripeOrderReconciliationOutcome.AlreadyTerminal, null)]
        [InlineData(StripeOrderReconciliationOutcome.StillOpen, 5)]
        [InlineData(StripeOrderReconciliationOutcome.Unresolved, 5)]
        [InlineData(StripeOrderReconciliationOutcome.StripeDisabled, 5)]
        [InlineData(StripeOrderReconciliationOutcome.MissingProviderSession, 60)]
        [InlineData(StripeOrderReconciliationOutcome.MissingInitializationSnapshot, 60)]
        [InlineData(StripeOrderReconciliationOutcome.NotFound, 60)]
        public void RetryDelay_DefersEveryOutcomeThatLeavesTheCheckoutPending(
            StripeOrderReconciliationOutcome outcome,
            int? expectedMinutes)
        {
            Assert.Equal(
                expectedMinutes is { } minutes ? TimeSpan.FromMinutes(minutes) : null,
                StripeCheckoutSweepState.RetryDelayFor(outcome));
        }

        [Fact]
        public void DeferredTransactions_AreExcludedUntilTheirBackoffEnds_ThenPruned()
        {
            var state = new StripeCheckoutSweepState();
            var stuck = Guid.NewGuid();
            var other = Guid.NewGuid();

            state.Defer(stuck, Now + StripeCheckoutSweepState.RetryBackoff);
            state.Defer(other, Now.AddMinutes(-1));

            Assert.Equal([stuck], state.DeferredTransactionIds(Now));
            Assert.Empty(state.DeferredTransactionIds(Now + StripeCheckoutSweepState.RetryBackoff));
            state.PruneExpired(Now);
            Assert.Equal(1, state.DeferredCount);
            state.PruneExpired(Now + StripeCheckoutSweepState.RetryBackoff);
            Assert.Equal(0, state.DeferredCount);
        }

        [Fact]
        public void DeferredTransactions_AreBounded_ByDroppingTheEntryDueSoonest()
        {
            var state = new StripeCheckoutSweepState();
            var soonest = Guid.NewGuid();
            state.Defer(soonest, Now.AddMinutes(1));
            for (var i = 1; i < StripeCheckoutSweepState.MaxDeferredTransactions; i++)
            {
                state.Defer(Guid.NewGuid(), Now.AddMinutes(30));
            }

            var newest = Guid.NewGuid();
            state.Defer(newest, Now.AddMinutes(5));

            Assert.Equal(StripeCheckoutSweepState.MaxDeferredTransactions, state.DeferredCount);
            var deferred = state.DeferredTransactionIds(Now);
            Assert.DoesNotContain(soonest, deferred);
            Assert.Contains(newest, deferred);
        }

        [Fact]
        public void MissingProviderSessionWarning_IsThrottledUntilTheCountChangesOr15MinutesPass()
        {
            var state = new StripeCheckoutSweepState();

            Assert.False(state.ShouldWarnAboutMissingProviderSessions(0, Now));
            Assert.True(state.ShouldWarnAboutMissingProviderSessions(2, Now));
            Assert.False(state.ShouldWarnAboutMissingProviderSessions(2, Now.AddMinutes(1)));
            Assert.True(state.ShouldWarnAboutMissingProviderSessions(3, Now.AddMinutes(2)));
            Assert.False(state.ShouldWarnAboutMissingProviderSessions(3, Now.AddMinutes(16)));
            Assert.True(state.ShouldWarnAboutMissingProviderSessions(3, Now.AddMinutes(17)));
            Assert.False(state.ShouldWarnAboutMissingProviderSessions(0, Now.AddMinutes(18)));
            Assert.True(state.ShouldWarnAboutMissingProviderSessions(3, Now.AddMinutes(19)));
        }

        [Theory]
        [InlineData(false, true, false, StripeCheckoutSweepStatus.SweeperDisabled)]
        [InlineData(true, false, false, StripeCheckoutSweepStatus.StripeDisabled)]
        [InlineData(true, true, true, StripeCheckoutSweepStatus.DemoContext)]
        public async Task Sweep_IsANoOp_WhenDisabledOrInADemoContext(
            bool sweeperEnabled,
            bool stripeEnabled,
            bool demo,
            StripeCheckoutSweepStatus expected)
        {
            var contexts = new Mock<IDbContextFactory<AppDbContext>>(MockBehavior.Strict);
            var reconciler = new Mock<IStripeOrderReconciler>(MockBehavior.Strict);
            var demoContext = new Mock<IDemoRequestContext>();
            demoContext.SetupGet(context => context.IsDemo).Returns(demo);
            var sweeper = new StripeCheckoutSweeper(
                contexts.Object,
                reconciler.Object,
                Options.Create(new StripeOptions { Enabled = stripeEnabled }),
                Options.Create(new StripeCheckoutSweeperOptions { Enabled = sweeperEnabled }),
                new StripeCheckoutSweepState(),
                TimeProvider.System,
                NullLogger<StripeCheckoutSweeper>.Instance,
                demoContext.Object);

            var result = await sweeper.SweepOnceAsync();

            Assert.Equal(expected, result.Status);
            Assert.Empty(result.Results);
            contexts.VerifyNoOtherCalls();
            reconciler.VerifyNoOtherCalls();
        }

        private static void AssertRegistered(
            IServiceCollection services,
            Type serviceType,
            Type implementationType,
            ServiceLifetime lifetime)
        {
            var descriptor = Assert.Single(services, item => item.ServiceType == serviceType);
            Assert.Equal(implementationType, descriptor.ImplementationType);
            Assert.Equal(lifetime, descriptor.Lifetime);
        }

        private static ServiceProvider CreateInfrastructureProvider(params (string Key, string Value)[] sweeper) =>
            CreateInfrastructureServices(sweeper).BuildServiceProvider();

        private static ServiceCollection CreateInfrastructureServices(params (string Key, string Value)[] sweeper)
        {
            var settings = new Dictionary<string, string?>
            {
                ["JWT:Key"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)),
                ["JWT:Issuer"] = "sweeper-issuer",
                ["JWT:Audience"] = "sweeper-audience",
            };
            foreach (var (key, value) in sweeper)
            {
                settings[$"{StripeCheckoutSweeperOptions.SectionName}:{key}"] = value;
            }

            var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IConfiguration>(configuration);
            services.AddInfrastructure(configuration);
            return services;
        }
    }
}
