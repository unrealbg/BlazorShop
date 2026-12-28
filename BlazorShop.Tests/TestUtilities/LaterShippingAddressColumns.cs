namespace BlazorShop.Testing;

using BlazorShop.Infrastructure.Data;

using Microsoft.EntityFrameworkCore;

/// <summary>
/// Migration tests that stop at an older schema still write users and orders through the current EF
/// model, so the later additive columns are shimmed for them and removed again.
/// </summary>
internal static class LaterShippingAddressColumns
{
    private const string Migration = "20261225161752_AddShippingAddress";
    private static readonly string[] Shared = ["ShippingAddressLine1", "ShippingAddressLine2", "ShippingCity", "ShippingPostalCode", "ShippingCountry"];
    private static readonly (string Table, string[] Columns)[] Tables =
    [
        ("AspNetUsers", Shared),
        ("Orders", [.. Shared, "ShippingRecipientName", "ShippingPhone", "ShippingNotes"]),
    ];

    public static Task AddAsync(AppDbContext db) =>
        AlterAsync(db, column => $"ADD COLUMN IF NOT EXISTS \"{column}\" text");

    public static async Task RemoveAsync(AppDbContext db)
    {
        if (!(await db.Database.GetAppliedMigrationsAsync()).Contains(Migration))
        {
            await AlterAsync(db, column => $"DROP COLUMN IF EXISTS \"{column}\"");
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
