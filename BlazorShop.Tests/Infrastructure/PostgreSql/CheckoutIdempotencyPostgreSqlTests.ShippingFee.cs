namespace BlazorShop.Tests.Infrastructure.PostgreSql
{
    using BlazorShop.Application.DTOs.Payment;
    using BlazorShop.Application.Options;
    using BlazorShop.Application.Services.Payment;
    using BlazorShop.Domain.Constants;
    using BlazorShop.Domain.Contracts.Payment;
    using BlazorShop.Domain.Entities;
    using BlazorShop.Domain.Entities.Payment;
    using BlazorShop.Infrastructure.Data;
    using BlazorShop.Infrastructure.Services;

    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.Options;

    using Npgsql;

    using Xunit;

    // Kept in this class so the CI PostgreSQL 16 filters run these cases too.
    public sealed partial class CheckoutIdempotencyPostgreSqlTests
    {
        private const string ShippingSettingsPrevious = "20261225161752_AddShippingAddress";
        private const string ShippingSettingsCurrent = "20261228111323_AddShippingSettings";

        public static TheoryData<Guid, int, decimal> ShippingFeeCheckouts => new()
        {
            { PaymentMethodIds.CashOnDelivery, 1, 4.99m },
            { PaymentMethodIds.BankTransfer, 1, 4.99m },
            { PaymentMethodIds.CreditCard, 1, 4.99m },
            { PaymentMethodIds.CashOnDelivery, 4, 0m },
            { PaymentMethodIds.BankTransfer, 4, 0m },
            { PaymentMethodIds.CreditCard, 4, 0m },
        };

        [Theory]
        [MemberData(nameof(ShippingFeeCheckouts))]
        public async Task ShippingFee_IsPersistedAndCharged_AndAReplayIgnoresLaterSettings(Guid paymentMethodId, int quantity, decimal fee)
        {
            await _database.ResetDatabaseAsync();
            await DeleteAdminSettingsAsync();
            try
            {
                var productId = await SeedProductAsync(quantity: 10, price: 25m);
                var checkout = CreateCheckout(paymentMethodId, productId, quantity);
                var provider = SucceedingProvider();
                var key = Guid.NewGuid();
                var subtotal = 25m * quantity;

                // No settings row yet: the default policy applies and checkout does not create one.
                var original = await ExecuteWithStoredPolicyAsync(checkout, key, provider);
                Assert.True(original.Success, original.Message);
                await using (var db = _database.CreateContext())
                {
                    Assert.Empty(await db.AdminSettings.ToListAsync());
                    db.AdminSettings.Add(new AdminSettings { StandardShippingFee = 9.50m, FreeShippingThreshold = null });
                    await db.SaveChangesAsync();
                }

                var replay = await ExecuteWithStoredPolicyAsync(checkout, key, provider);
                Assert.True(replay.IsReplay);
                Assert.Equal(original.Payload!.OrderId, replay.Payload!.OrderId);
                Assert.Equal(original.Payload.BankTransfer?.Amount, replay.Payload.BankTransfer?.Amount);
                if (paymentMethodId == PaymentMethodIds.BankTransfer)
                {
                    Assert.Equal(subtotal + fee, original.Payload.BankTransfer!.Amount);
                }

                await using (var db = _database.CreateContext())
                {
                    AssertAmounts(await db.Orders.SingleAsync(), subtotal, fee);
                    if (paymentMethodId == PaymentMethodIds.CreditCard)
                    {
                        var expectedMinor = CurrencyMoney.ToMinorUnits(subtotal + fee, "EUR");
                        Assert.Equal(expectedMinor, (await db.PaymentTransactions.SingleAsync()).ExpectedAmountMinor);
                        var initialization = Assert.Single(provider.Calls).Initialization;
                        Assert.Equal(expectedMinor, initialization.Lines.Sum(line => line.UnitAmount * line.Quantity));
                        Assert.Equal(fee > 0m ? ["Shipping"] : [], initialization.Lines.Where(line => line.ProductId == Guid.Empty).Select(line => line.ProductName));
                    }
                }

                // A new order pays by the settings stored now.
                var next = await ExecuteWithStoredPolicyAsync(checkout, Guid.NewGuid(), provider);
                Assert.True(next.Success, next.Message);
                await using var assertion = _database.CreateContext();
                AssertAmounts(await assertion.Orders.SingleAsync(order => order.Id == next.Payload!.OrderId), subtotal, 9.50m);
            }
            finally
            {
                await DeleteAdminSettingsAsync();
            }
        }

        [Fact]
        public async Task AddShippingSettingsMigration_GivesExistingRowsTheDefaults_AndRollsBackAndForward()
        {
            await _database.ResetDatabaseAsync();
            await DeleteAdminSettingsAsync();
            await using var db = _database.CreateContext();
            try
            {
                await db.Database.MigrateAsync(ShippingSettingsPrevious);
                Assert.False(await HasColumnAsync(db, "AdminSettings", "StandardShippingFee"));
                await InsertOldAdminSettingsAsync(db, "Existing store");
                await db.Database.ExecuteSqlRawAsync("""
                    INSERT INTO "Orders" ("Id", "UserId", "OrderStatus", "PaymentStatus", "PaymentMethod", "FulfillmentStatus", "Reference",
                        "TotalAmount", "SubtotalAmount", "DiscountAmount", "ShippingAmount", "TaxAmount", "Currency", "CreatedOn")
                    VALUES (gen_random_uuid(), 'existing-user', 'Confirmed', 'Pending', 'CashOnDelivery', 'NotStarted', 'EXISTING-1',
                        20, 20, 0, 0, 0, 'EUR', now())
                    """);

                for (var pass = 0; pass < 2; pass++)
                {
                    await db.Database.MigrateAsync(ShippingSettingsCurrent);
                    db.ChangeTracker.Clear();
                    var upgraded = await db.AdminSettings.SingleAsync();
                    Assert.Equal("Existing store", upgraded.StoreName);
                    Assert.Equal(ShippingConstraints.DefaultStandardShippingFee, upgraded.StandardShippingFee);
                    Assert.Equal(ShippingConstraints.DefaultFreeShippingThreshold, upgraded.FreeShippingThreshold);
                    AssertAmounts(await db.Orders.AsNoTracking().SingleAsync(), 20m, 0m);
                    if (pass == 0)
                    {
                        await db.Database.MigrateAsync(ShippingSettingsPrevious);
                        Assert.False(await HasColumnAsync(db, "AdminSettings", "FreeShippingThreshold"));
                        AssertAmounts(await db.Orders.AsNoTracking().SingleAsync(), 20m, 0m);
                    }
                }

                // Zero and null are real choices and must not turn into the database defaults.
                await DeleteAdminSettingsAsync();
                db.ChangeTracker.Clear();
                db.AdminSettings.Add(new AdminSettings { StandardShippingFee = 0m, FreeShippingThreshold = null });
                await db.SaveChangesAsync();
                var stored = await db.AdminSettings.AsNoTracking().SingleAsync();
                Assert.Equal((0m, null), (stored.StandardShippingFee, stored.FreeShippingThreshold));

                // An older API that does not know the columns can still create its row.
                await DeleteAdminSettingsAsync();
                await InsertOldAdminSettingsAsync(db, "Older API");
                Assert.Equal(4.99m, (await db.AdminSettings.AsNoTracking().SingleAsync()).StandardShippingFee);

                foreach (var change in new[]
                {
                    "UPDATE \"AdminSettings\" SET \"StandardShippingFee\" = -0.01",
                    "UPDATE \"AdminSettings\" SET \"FreeShippingThreshold\" = 0",
                })
                {
                    var refused = await Assert.ThrowsAsync<PostgresException>(() =>
                        db.Database.ExecuteSqlRawAsync(change));
                    Assert.Equal(PostgresErrorCodes.CheckViolation, refused.SqlState);
                }
            }
            finally
            {
                await db.Database.MigrateAsync();
                await DeleteAdminSettingsAsync();
            }
        }

        private static void AssertAmounts(Order order, decimal subtotal, decimal fee) =>
            Assert.Equal(
                (subtotal, fee, 0m, 0m, subtotal + fee),
                (order.SubtotalAmount, order.ShippingAmount, order.DiscountAmount, order.TaxAmount, order.TotalAmount));

        // The production provider on the test database, not a fixed policy.
        private async Task<CheckoutExecutionResult> ExecuteWithStoredPolicyAsync(
            Checkout checkout,
            Guid key,
            RecordingPaymentService provider)
        {
            await using var settings = _database.CreateContext();
            return await ExecuteAsync(
                checkout,
                "customer-1",
                key,
                provider,
                shippingPolicy: new ShippingPolicyProvider(settings, Options.Create(new CommerceOptions { Currency = "EUR" })));
        }

        private async Task DeleteAdminSettingsAsync()
        {
            await using var db = _database.CreateContext();
            await db.AdminSettings.ExecuteDeleteAsync();
        }

        private static Task InsertOldAdminSettingsAsync(AppDbContext db, string storeName) => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "AdminSettings" ("Id", "StoreName", "StoreSupportEmail", "StoreSupportPhone", "DefaultCurrency", "DefaultCulture",
                "MaintenanceModeEnabled", "MaintenanceMessage", "AllowGuestCheckout", "DefaultShippingStatus", "AutoConfirmPaidOrders",
                "OrderReferencePrefix", "SmtpHost", "SmtpFromEmail", "SmtpFromDisplayName")
            VALUES (gen_random_uuid(), {storeName}, '', '', 'EUR', 'en-US', false, '', false, 'PendingShipment', false, 'BS', '', '', '')
            """);
    }
}
