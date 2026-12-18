namespace BlazorShop.Tests.Infrastructure.PostgreSql
{
    using System.Collections.Concurrent;
    using System.Net;
    using System.Net.Http.Json;

    using BlazorShop.Application.DTOs;
    using BlazorShop.Application.DTOs.Admin.PaymentEvents;
    using BlazorShop.Application.DTOs.Payment;
    using BlazorShop.Domain.Contracts;
    using BlazorShop.Domain.Entities.Payment;
    using BlazorShop.Infrastructure.Services;

    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.DependencyInjection;

    using Npgsql;

    using Xunit;

    using static RefreshEligibilityHttpTests;

    // Contradictory Stripe payments surfaced as RequiresAttention (WP5a), through the real webhook
    // endpoint, admin API, Identity and PostgreSQL. Kept in this class so the CI PostgreSQL 16
    // filter runs these tests too. Only the signature check is replaced: the parser returns the
    // event registered for each payload.
    public sealed partial class CheckoutIdempotencyPostgreSqlTests
    {
        private const string AttentionMigrationPrevious = "20261217154813_AddRefreshTokenFamilyBounds";
        private const string AttentionMigrationCurrent = "20261218075700_AddPaymentEventAttention";

        [Theory]
        [InlineData("checkout.session.expired", PaymentTransactionStatus.Cancelled, OrderPaymentStatus.Cancelled)]
        [InlineData("checkout.session.async_payment_failed", PaymentTransactionStatus.Failed, OrderPaymentStatus.Failed)]
        public async Task PaidWebhookAfterLocalTermination_RequiresAttention_LeavesStockAlone_AndReplaysAsDuplicate(
            string terminatingEvent,
            PaymentTransactionStatus localStatus,
            OrderPaymentStatus localOrderStatus)
        {
            var placed = await PlaceAbandonedCardCheckoutAsync(StripePaymentRecoveryOutcome.Unresolved);
            var webhook = new RegisteredWebhookParser();
            await using var api = await CreateWebhookHostAsync(webhook);
            var identity = await ReadProviderIdentityAsync(placed);

            using var terminated = await PostWebhookAsync(api, webhook, StripeEvent(placed, identity, "evt_terminate", terminatingEvent, paymentStatus: "unpaid"));
            using var paid = await PostWebhookAsync(api, webhook, StripeEvent(placed, identity, "evt_paid_late"));
            using var replay = await PostWebhookAsync(api, webhook, StripeEvent(placed, identity, "evt_paid_late"));

            Assert.Equal(HttpStatusCode.OK, terminated.StatusCode);
            Assert.Equal(HttpStatusCode.OK, paid.StatusCode);
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            await AssertSweptStateAsync(placed, localStatus, localOrderStatus, InventoryReservationStatus.Released, expectedStock: 2);
            await using var context = _database.CreateContext();
            var ledger = await context.PaymentProviderEvents.SingleAsync(item => item.ProviderEventId == "evt_paid_late");
            Assert.Equal(PaymentProviderEventOutcome.RequiresAttention, ledger.ProcessingOutcome);
            Assert.Equal(placed.OrderId, ledger.OrderId);
            Assert.Equal(placed.PaymentTransactionId, ledger.PaymentTransactionId);
            Assert.Contains($"Illegal payment transition {localStatus} -> Paid", ledger.FailureReason, StringComparison.Ordinal);
            Assert.Null(ledger.ResolvedOn);
            Assert.Equal(2, await context.PaymentProviderEvents.CountAsync());
        }

        [Fact]
        public async Task PaidWebhookWithWrongAmount_RequiresAttention_AndKeepsTheOrderLinked()
        {
            var placed = await PlaceAbandonedCardCheckoutAsync(StripePaymentRecoveryOutcome.Unresolved);
            var webhook = new RegisteredWebhookParser();
            await using var api = await CreateWebhookHostAsync(webhook);
            var identity = await ReadProviderIdentityAsync(placed);

            using var response = await PostWebhookAsync(
                api,
                webhook,
                StripeEvent(placed, identity, "evt_wrong_amount") with { AmountTotal = placed.ExpectedAmountMinor + 1 });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            await AssertStillReservedAsync(placed);
            await using var context = _database.CreateContext();
            var ledger = await context.PaymentProviderEvents.SingleAsync();
            Assert.Equal(PaymentProviderEventOutcome.RequiresAttention, ledger.ProcessingOutcome);
            Assert.Equal(placed.OrderId, ledger.OrderId);
            Assert.Contains("Stripe amount mismatch", ledger.FailureReason, StringComparison.Ordinal);
        }

        [Fact]
        public async Task PaidWebhookForAnUnknownLocalOrder_RequiresAttention_WithNullForeignKeysAndTheIdsKeptAsText()
        {
            await _database.ResetDatabaseAsync();
            var webhook = new RegisteredWebhookParser();
            await using var api = await CreateWebhookHostAsync(webhook);
            var unknownOrderId = Guid.NewGuid();
            var unknownTransactionId = Guid.NewGuid();

            using var response = await PostWebhookAsync(api, webhook, new StripeWebhookEventData(
                "evt_unknown_order",
                "checkout.session.completed",
                DateTime.UtcNow,
                "cs_unknown_order",
                "pi_unknown_order",
                unknownOrderId,
                unknownOrderId.ToString("D"),
                unknownTransactionId,
                "paid",
                2500,
                "eur",
                "complete"));

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            await using var context = _database.CreateContext();
            var ledger = await context.PaymentProviderEvents.SingleAsync();
            Assert.Equal(PaymentProviderEventOutcome.RequiresAttention, ledger.ProcessingOutcome);
            Assert.Null(ledger.OrderId);
            Assert.Null(ledger.PaymentTransactionId);
            Assert.Contains(unknownOrderId.ToString("D"), ledger.FailureReason, StringComparison.Ordinal);
            Assert.Contains(unknownTransactionId.ToString("D"), ledger.FailureReason, StringComparison.Ordinal);
            Assert.Contains("session=cs_unknown_order", ledger.FailureReason, StringComparison.Ordinal);
            Assert.Contains("payment_intent=pi_unknown_order", ledger.FailureReason, StringComparison.Ordinal);
            Assert.Empty(await context.Orders.ToListAsync());
        }

        [Fact]
        public async Task FailureAfterPayment_BlocksFulfillmentUntilAnAdminResolvesIt_ThenFulfillmentProceeds()
        {
            var placed = await PlaceAbandonedCardCheckoutAsync(StripePaymentRecoveryOutcome.Unresolved);
            var webhook = new RegisteredWebhookParser();
            await using var api = await CreateWebhookHostAsync(webhook);
            var identity = await ReadProviderIdentityAsync(placed);
            var adminUser = await api.CreateUserAsync("Admin");
            var admin = await api.LoginAsync(adminUser);
            using (var paid = await PostWebhookAsync(api, webhook, StripeEvent(placed, identity, "evt_paid")))
            {
                Assert.Equal(HttpStatusCode.OK, paid.StatusCode);
            }

            using var failed = await PostWebhookAsync(
                api,
                webhook,
                StripeEvent(placed, identity, "evt_failed_after_paid", "checkout.session.async_payment_failed", paymentStatus: "unpaid"));

            Assert.Equal(HttpStatusCode.OK, failed.StatusCode);
            await AssertSweptStateAsync(placed, PaymentTransactionStatus.Paid, OrderPaymentStatus.Paid, InventoryReservationStatus.Consumed, expectedStock: 1);
            Guid eventId;
            string orderReference;
            await using (var context = _database.CreateContext())
            {
                var ledger = await context.PaymentProviderEvents.SingleAsync(item => item.ProviderEventId == "evt_failed_after_paid");
                Assert.Equal(PaymentProviderEventOutcome.RequiresAttention, ledger.ProcessingOutcome);
                eventId = ledger.Id;
                orderReference = (await context.Orders.SingleAsync()).Reference;
            }

            Assert.True((await GetAdminOrderAsync(api, admin, placed.OrderId)).RequiresPaymentAttention);
            Assert.Equal(1, await CountAttentionAsync(api, admin, "unresolved"));
            using (var blocked = await ShipAsync(api, admin, placed.OrderId))
            {
                Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
                Assert.Equal(
                    OrderTrackingService.UnresolvedPaymentAttentionMessage,
                    (await blocked.Content.ReadFromJsonAsync<ServiceResponse<GetOrder>>())!.Message);
            }

            var listed = await api.SendAsync(HttpMethod.Get, "/api/admin/payment-events?status=unresolved", admin);
            var page = await listed.Content.ReadFromJsonAsync<PagedResult<AdminPaymentEventDto>>();
            var item = Assert.Single(page!.Items);
            Assert.Equal(eventId, item.Id);
            Assert.Equal("evt_failed_after_paid", item.ProviderEventId);
            Assert.Equal(orderReference, item.OrderReference);
            Assert.Equal(placed.ExpectedAmountMinor, item.ExpectedAmountMinor);

            using (var missingNote = await ResolveAsync(api, admin, eventId, "   "))
            {
                Assert.Equal(HttpStatusCode.BadRequest, missingNote.StatusCode);
            }

            using var resolved = await ResolveAsync(api, admin, eventId, "  Customer refunded in the Stripe Dashboard.  ");
            using var repeat = await ResolveAsync(api, admin, eventId, "A second note is ignored.");

            Assert.Equal(HttpStatusCode.OK, resolved.StatusCode);
            Assert.Equal(HttpStatusCode.OK, repeat.StatusCode);
            var resolvedEvent = (await resolved.Content.ReadFromJsonAsync<ServiceResponse<AdminPaymentEventDto>>())!.Payload!;
            Assert.Equal("Customer refunded in the Stripe Dashboard.", resolvedEvent.ResolutionNote);
            Assert.Equal(adminUser.Id, resolvedEvent.ResolvedByUserId);
            Assert.NotNull(resolvedEvent.ResolvedOn);
            Assert.Equal("Customer refunded in the Stripe Dashboard.", (await repeat.Content.ReadFromJsonAsync<ServiceResponse<AdminPaymentEventDto>>())!.Payload!.ResolutionNote);
            await AssertAuditCountAsync(eventId, 1);
            Assert.False((await GetAdminOrderAsync(api, admin, placed.OrderId)).RequiresPaymentAttention);
            Assert.Equal(0, await CountAttentionAsync(api, admin, "unresolved"));
            Assert.Equal(1, await CountAttentionAsync(api, admin, "resolved"));
            using var shipped = await ShipAsync(api, admin, placed.OrderId);
            Assert.Equal(HttpStatusCode.OK, shipped.StatusCode);
            await using var assertionContext = _database.CreateContext();
            Assert.Equal(FulfillmentStatus.Shipped, (await assertionContext.Orders.SingleAsync()).FulfillmentStatus);
        }

        [Fact]
        public async Task ExpiryAfterPayment_StaysRejected_AndDoesNotBlockFulfillment()
        {
            var placed = await PlaceAbandonedCardCheckoutAsync(StripePaymentRecoveryOutcome.Unresolved);
            var webhook = new RegisteredWebhookParser();
            await using var api = await CreateWebhookHostAsync(webhook);
            var identity = await ReadProviderIdentityAsync(placed);
            var admin = await api.LoginAsync(await api.CreateUserAsync("Admin"));

            using var paid = await PostWebhookAsync(api, webhook, StripeEvent(placed, identity, "evt_paid"));
            using var expired = await PostWebhookAsync(
                api,
                webhook,
                StripeEvent(placed, identity, "evt_expired_after_paid", "checkout.session.expired", paymentStatus: "unpaid"));

            Assert.Equal(HttpStatusCode.OK, expired.StatusCode);
            await using (var context = _database.CreateContext())
            {
                Assert.Equal(
                    PaymentProviderEventOutcome.Rejected,
                    (await context.PaymentProviderEvents.SingleAsync(item => item.ProviderEventId == "evt_expired_after_paid")).ProcessingOutcome);
            }

            Assert.Equal(0, await CountAttentionAsync(api, admin, "all"));
            Assert.False((await GetAdminOrderAsync(api, admin, placed.OrderId)).RequiresPaymentAttention);
            using var shipped = await ShipAsync(api, admin, placed.OrderId);
            Assert.Equal(HttpStatusCode.OK, shipped.StatusCode);
        }

        [Fact]
        public async Task PaymentEventsApi_RequiresTheAdminRole_AndRefusesEventsThatNeedNoAttention()
        {
            var placed = await PlaceAbandonedCardCheckoutAsync(StripePaymentRecoveryOutcome.Unresolved);
            var webhook = new RegisteredWebhookParser();
            await using var api = await CreateWebhookHostAsync(webhook);
            var identity = await ReadProviderIdentityAsync(placed);
            var customer = await api.LoginAsync(await api.CreateUserAsync("User"));
            var admin = await api.LoginAsync(await api.CreateUserAsync("Admin"));
            using (var paid = await PostWebhookAsync(api, webhook, StripeEvent(placed, identity, "evt_paid")))
            {
                Assert.Equal(HttpStatusCode.OK, paid.StatusCode);
            }

            Guid processedEventId;
            await using (var context = _database.CreateContext())
            {
                processedEventId = (await context.PaymentProviderEvents.SingleAsync()).Id;
            }

            using var anonymous = await api.SendRawAsync(new HttpRequestMessage(HttpMethod.Get, "/api/admin/payment-events"));
            using var anonymousResolve = await api.SendRawAsync(new HttpRequestMessage(HttpMethod.Post, $"/api/admin/payment-events/{processedEventId}/resolve")
            {
                Content = JsonContent.Create(new ResolvePaymentEventRequest { ResolutionNote = "x" }),
            });
            using var forbidden = await api.SendAsync(HttpMethod.Get, "/api/admin/payment-events/count", customer);
            using var forbiddenResolve = await ResolveAsync(api, customer, processedEventId, "x");
            using var allowed = await api.SendAsync(HttpMethod.Get, "/api/admin/payment-events?status=all", admin);
            using var notAttention = await ResolveAsync(api, admin, processedEventId, "Nothing to resolve.");
            using var unknown = await ResolveAsync(api, admin, Guid.NewGuid(), "Nothing to resolve.");
            using var badStatus = await api.SendAsync(HttpMethod.Get, "/api/admin/payment-events?status=pending", admin);

            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, anonymousResolve.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, forbiddenResolve.StatusCode);
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, notAttention.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, badStatus.StatusCode);
            await using var assertionContext = _database.CreateContext();
            Assert.Null((await assertionContext.PaymentProviderEvents.SingleAsync()).ResolvedOn);
        }

        [Fact]
        public async Task ConcurrentResolves_RecordOneNoteAndOneAuditEntry()
        {
            var placed = await PlaceAbandonedCardCheckoutAsync(StripePaymentRecoveryOutcome.Unresolved);
            var webhook = new RegisteredWebhookParser();
            await using var api = await CreateWebhookHostAsync(webhook);
            var identity = await ReadProviderIdentityAsync(placed);
            var admin = await api.LoginAsync(await api.CreateUserAsync("Admin"));
            using (var mismatch = await PostWebhookAsync(
                api,
                webhook,
                StripeEvent(placed, identity, "evt_concurrent") with { AmountTotal = placed.ExpectedAmountMinor + 5 }))
            {
                Assert.Equal(HttpStatusCode.OK, mismatch.StatusCode);
            }

            Guid eventId;
            await using (var context = _database.CreateContext())
            {
                eventId = (await context.PaymentProviderEvents.SingleAsync()).Id;
            }

            var results = await Task.WhenAll(Enumerable.Range(0, 4)
                .Select(index => ResolveAsync(api, admin, eventId, $"Resolution {index}.")));

            Assert.All(results, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
            var notes = new HashSet<string>();
            foreach (var response in results)
            {
                notes.Add((await response.Content.ReadFromJsonAsync<ServiceResponse<AdminPaymentEventDto>>())!.Payload!.ResolutionNote!);
                response.Dispose();
            }

            // Every caller sees the single note that won.
            Assert.Single(notes);
            await AssertAuditCountAsync(eventId, 1);
        }

        [Fact]
        public async Task AddPaymentEventAttentionMigration_WidensAndStores_AndRefusesARollbackThatWouldLoseAttentionRecords()
        {
            await _database.ResetDatabaseAsync();
            await using var db = _database.CreateContext();
            try
            {
                await db.Database.MigrateAsync(AttentionMigrationPrevious);
                Assert.Equal(16, await OutcomeColumnLengthAsync(db));
                Assert.False(await ColumnExistsAsync(db, "ResolutionNote"));

                await db.Database.MigrateAsync(AttentionMigrationCurrent);
                Assert.Equal(32, await OutcomeColumnLengthAsync(db));
                var eventId = Guid.NewGuid();
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO "PaymentProviderEvents"
                        ("Id", "Provider", "ProviderEventId", "EventType", "ProviderCreatedOn", "ProcessingOutcome",
                         "ReceivedOn", "ResolvedOn", "ResolvedByUserId", "ResolutionNote")
                    VALUES ({eventId}, 'Stripe', 'evt_migration', 'checkout.session.completed', {DateTime.UtcNow},
                            'RequiresAttention', {DateTime.UtcNow}, {DateTime.UtcNow}, 'admin-1', 'Refunded.')
                    """);
                var stored = await db.PaymentProviderEvents.AsNoTracking().SingleAsync();
                Assert.Equal(PaymentProviderEventOutcome.RequiresAttention, stored.ProcessingOutcome);
                Assert.Equal("Refunded.", stored.ResolutionNote);

                // An attention record blocks the rollback...
                await Assert.ThrowsAsync<PostgresException>(() => db.Database.MigrateAsync(AttentionMigrationPrevious));
                Assert.Contains(AttentionMigrationCurrent, await db.Database.GetAppliedMigrationsAsync());

                // ...and so does an operator note left on any other outcome.
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"""UPDATE "PaymentProviderEvents" SET "ProcessingOutcome" = 'Rejected', "ResolvedOn" = NULL, "ResolvedByUserId" = NULL WHERE "Id" = {eventId}""");
                await Assert.ThrowsAsync<PostgresException>(() => db.Database.MigrateAsync(AttentionMigrationPrevious));

                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"""UPDATE "PaymentProviderEvents" SET "ResolutionNote" = NULL WHERE "Id" = {eventId}""");
                await db.Database.MigrateAsync(AttentionMigrationPrevious);
                Assert.DoesNotContain(AttentionMigrationCurrent, await db.Database.GetAppliedMigrationsAsync());
                Assert.Equal(16, await OutcomeColumnLengthAsync(db));
                Assert.False(await ColumnExistsAsync(db, "ResolvedOn"));

                await db.Database.MigrateAsync(AttentionMigrationCurrent);
                Assert.Equal(32, await OutcomeColumnLengthAsync(db));
                Assert.True(await ColumnExistsAsync(db, "ResolutionNote"));
            }
            finally
            {
                await db.Database.MigrateAsync();
            }
        }

        private Task<IdentityHttpHost> CreateWebhookHostAsync(RegisteredWebhookParser parser) => IdentityHttpHost.CreateAsync(
            _database.ConnectionString,
            configureServices: services => services.AddSingleton<IStripeWebhookEventParser>(parser),
            settings: new Dictionary<string, string?> { ["Stripe:WebhookSecret"] = "whsec_attention_tests" });

        private static async Task<HttpResponseMessage> PostWebhookAsync(
            IdentityHttpHost api,
            RegisteredWebhookParser parser,
            StripeWebhookEventData providerEvent)
        {
            var payload = parser.Register(providerEvent);
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/stripe/webhook")
            {
                Content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json"),
            };
            request.Headers.Add("Stripe-Signature", "t=1,v1=test");
            return await api.SendRawAsync(request);
        }

        private async Task<(string SessionId, string PaymentIntentId)> ReadProviderIdentityAsync(PlacedCardCheckout placed)
        {
            await using var context = _database.CreateContext();
            var transaction = await context.PaymentTransactions.AsNoTracking()
                .SingleAsync(item => item.Id == placed.PaymentTransactionId);
            return (transaction.ProviderSessionId!, transaction.ProviderPaymentIntentId!);
        }

        private static StripeWebhookEventData StripeEvent(
            PlacedCardCheckout placed,
            (string SessionId, string PaymentIntentId) identity,
            string eventId,
            string eventType = "checkout.session.completed",
            string? paymentStatus = "paid") => new(
                eventId,
                eventType,
                DateTime.UtcNow,
                identity.SessionId,
                identity.PaymentIntentId,
                placed.OrderId,
                placed.OrderId.ToString("D"),
                placed.PaymentTransactionId,
                paymentStatus,
                placed.ExpectedAmountMinor,
                placed.Currency.ToLowerInvariant(),
                "complete");

        private static async Task<GetOrder> GetAdminOrderAsync(IdentityHttpHost api, Session admin, Guid orderId)
        {
            using var response = await api.SendAsync(HttpMethod.Get, $"/api/admin/orders/{orderId}", admin);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<GetOrder>())!;
        }

        private static async Task<int> CountAttentionAsync(IdentityHttpHost api, Session admin, string status)
        {
            using var response = await api.SendAsync(HttpMethod.Get, $"/api/admin/payment-events/count?status={status}", admin);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<AdminPaymentEventCountDto>())!.Count;
        }

        private static Task<HttpResponseMessage> ShipAsync(IdentityHttpHost api, Session admin, Guid orderId) =>
            api.SendAsync(HttpMethod.Put, $"/api/admin/orders/{orderId}/shipping-status", admin, new { fulfillmentStatus = "Shipped" });

        private static Task<HttpResponseMessage> ResolveAsync(IdentityHttpHost api, Session session, Guid eventId, string note) =>
            api.SendAsync(
                HttpMethod.Post,
                $"/api/admin/payment-events/{eventId}/resolve",
                session,
                new ResolvePaymentEventRequest { ResolutionNote = note });

        private async Task AssertAuditCountAsync(Guid eventId, int expected)
        {
            await using var context = _database.CreateContext();
            Assert.Equal(
                expected,
                await context.AdminAuditLogs.CountAsync(log => log.EntityType == "PaymentEvent"
                    && log.EntityId == eventId.ToString()
                    && log.Action == "PaymentEvent.AttentionResolved"));
        }

        private static async Task<int> OutcomeColumnLengthAsync(DbContext db)
        {
            var connection = db.Database.GetDbConnection();
            await db.Database.OpenConnectionAsync();
            try
            {
                await using var command = connection.CreateCommand();
                command.CommandText = """
                    SELECT character_maximum_length FROM information_schema.columns
                    WHERE table_name = 'PaymentProviderEvents' AND column_name = 'ProcessingOutcome'
                    """;
                return Convert.ToInt32(await command.ExecuteScalarAsync());
            }
            finally
            {
                await db.Database.CloseConnectionAsync();
            }
        }

        private static async Task<bool> ColumnExistsAsync(DbContext db, string column)
        {
            var connection = db.Database.GetDbConnection();
            await db.Database.OpenConnectionAsync();
            try
            {
                await using var command = connection.CreateCommand();
                command.CommandText = $"""
                    SELECT COUNT(*) FROM information_schema.columns
                    WHERE table_name = 'PaymentProviderEvents' AND column_name = '{column}'
                    """;
                return Convert.ToInt64(await command.ExecuteScalarAsync()) == 1;
            }
            finally
            {
                await db.Database.CloseConnectionAsync();
            }
        }

        /// <summary>Stands in for Stripe signature verification: each payload maps to one registered event.</summary>
        private sealed class RegisteredWebhookParser : IStripeWebhookEventParser
        {
            private readonly ConcurrentDictionary<string, StripeWebhookEventData> _events = new();

            public string Register(StripeWebhookEventData providerEvent)
            {
                var payload = $"{{\"id\":\"{providerEvent.EventId}\",\"type\":\"{providerEvent.EventType}\",\"amount\":{providerEvent.AmountTotal ?? 0}}}";
                _events[payload] = providerEvent;
                return payload;
            }

            public StripeWebhookEventData Parse(string payload, string signature, string webhookSecret) =>
                _events.TryGetValue(payload, out var providerEvent)
                    ? providerEvent
                    : throw new StripeWebhookSignatureException(new InvalidOperationException("Unregistered test payload."));
        }
    }
}
