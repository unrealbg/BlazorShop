namespace BlazorShop.Tests.Infrastructure.PostgreSql
{
    using Microsoft.EntityFrameworkCore;

    using Npgsql;

    using Xunit;

    // Kept in this class so the CI PostgreSQL 16 filter runs the migration test too.
    public sealed partial class CheckoutIdempotencyPostgreSqlTests
    {
        private const string ShippingMigrationPrevious = "20261218075700_AddPaymentEventAttention";
        private const string ShippingMigrationCurrent = "20261225161752_AddShippingAddress";

        [Fact]
        public async Task AddShippingAddressMigration_KeepsExistingRows_AndRefusesARollbackThatWouldLoseAddresses()
        {
            await _database.ResetDatabaseAsync();
            await using var db = _database.CreateContext();
            try
            {
                await db.Database.MigrateAsync(ShippingMigrationPrevious);
                Assert.False(await HasColumnAsync(db, "Orders", "ShippingRecipientName"));
                var userId = Guid.NewGuid().ToString();
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO "AspNetUsers" ("Id", "FullName", "UserName", "CreatedOn", "RequirePasswordChange",
                        "EmailConfirmed", "PhoneNumberConfirmed", "TwoFactorEnabled", "LockoutEnabled", "AccessFailedCount")
                    VALUES ({userId}, 'Existing customer', 'existing', {DateTime.UtcNow}, false, true, false, false, true, 0)
                    """);

                await db.Database.MigrateAsync(ShippingMigrationCurrent);
                var existing = await db.Users.AsNoTracking().SingleAsync(user => user.Id == userId);
                Assert.Equal("Existing customer", existing.FullName);
                Assert.Null(existing.ShippingAddressLine1);
                Assert.True(await HasColumnAsync(db, "Orders", "ShippingRecipientName"));

                // Nothing is lost, so the rollback is allowed and repeatable...
                await db.Database.MigrateAsync(ShippingMigrationPrevious);
                Assert.False(await HasColumnAsync(db, "AspNetUsers", "ShippingAddressLine1"));
                await db.Database.MigrateAsync(ShippingMigrationCurrent);

                // ...until one address exists.
                await db.Database.ExecuteSqlInterpolatedAsync($"""UPDATE "AspNetUsers" SET "ShippingCity" = 'Sofia' WHERE "Id" = {userId}""");
                await Assert.ThrowsAsync<PostgresException>(() => db.Database.MigrateAsync(ShippingMigrationPrevious));
                Assert.Contains(ShippingMigrationCurrent, await db.Database.GetAppliedMigrationsAsync());
                Assert.Equal("Sofia", (await db.Users.AsNoTracking().SingleAsync(user => user.Id == userId)).ShippingCity);
            }
            finally
            {
                await db.Database.MigrateAsync();
                // Users survive the shared reset; a saved address would block the other rollback tests.
                await db.Users.Where(user => user.UserName == "existing").ExecuteDeleteAsync();
            }
        }

        private static async Task<bool> HasColumnAsync(BlazorShop.Infrastructure.Data.AppDbContext db, string table, string column) =>
            await db.Database.SqlQuery<int>(
                $"""SELECT COUNT(*)::int AS "Value" FROM information_schema.columns WHERE table_schema = 'public' AND table_name = {table} AND column_name = {column}""")
                .SingleAsync() == 1;
    }
}
