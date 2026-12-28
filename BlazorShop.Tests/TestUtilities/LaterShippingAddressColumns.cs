namespace BlazorShop.Testing;

using BlazorShop.Infrastructure.Data;

using Microsoft.EntityFrameworkCore;

/// <summary>
/// Migration tests that stop at an older schema still write users and orders, and read the shipping
/// settings, through the current EF model, so the later additive columns are shimmed for them and removed again.
/// </summary>
internal static class LaterShippingAddressColumns
{
    private const string Migration = "20261225161752_AddShippingAddress";
    private const string SettingsMigration = "20261228111323_AddShippingSettings";
    private static readonly string[] Shared = ["ShippingAddressLine1", "ShippingAddressLine2", "ShippingCity", "ShippingPostalCode", "ShippingCountry"];
    private static readonly (string Table, string[] Columns)[] Tables =
    [
        ("AspNetUsers", Shared),
        ("Orders", [.. Shared, "ShippingRecipientName", "ShippingPhone", "ShippingNotes"]),
    ];

    public static async Task AddAsync(AppDbContext db)
    {
        await AlterAsync(db, column => $"ADD COLUMN IF NOT EXISTS \"{column}\" text");
        await db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE "AdminSettings"
                ADD COLUMN IF NOT EXISTS "StandardShippingFee" numeric(18,2) NOT NULL DEFAULT 4.99,
                ADD COLUMN IF NOT EXISTS "FreeShippingThreshold" numeric(18,2) DEFAULT 100;
            """);
    }

    public static async Task RemoveAsync(AppDbContext db)
    {
        var applied = (await db.Database.GetAppliedMigrationsAsync()).ToHashSet();
        if (!applied.Contains(Migration))
        {
            await AlterAsync(db, column => $"DROP COLUMN IF EXISTS \"{column}\"");
        }

        if (!applied.Contains(SettingsMigration))
        {
            await db.Database.ExecuteSqlRawAsync("""
                ALTER TABLE "AdminSettings"
                    DROP COLUMN IF EXISTS "StandardShippingFee",
                    DROP COLUMN IF EXISTS "FreeShippingThreshold";
                """);
        }
    }

    private static async Task AlterAsync(AppDbContext db, Func<string, string> action)
    {
        foreach (var (table, columns) in Tables)
        {
            var sql = $"ALTER TABLE \"{table}\" {string.Join(", ", columns.Select(action))}";
            await db.Database.ExecuteSqlRawAsync(sql);
        }
    }
}
