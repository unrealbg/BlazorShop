namespace BlazorShop.Tests.Infrastructure.PostgreSql;

using BlazorShop.Infrastructure.Data;
using BlazorShop.Testing;
using Microsoft.EntityFrameworkCore;
using Xunit;
using static RefreshEligibilityHttpTests;

[Collection(PostgreSqlCollection.Name)]
public sealed class RefreshTokenFamilyMigrationTests(PostgreSqlFixture database) : IAsyncLifetime
{
    private const string Previous = "20261101131138_AddRegistrationConfirmationOutbox";
    private const string Current = "20261217154813_AddRefreshTokenFamilyBounds";
    private static readonly DateTime Origin = new(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc);

    public Task InitializeAsync() => database.ResetDatabaseAsync();

    public async Task DisposeAsync()
    {
        await using var db = database.CreateContext();
        await LaterShippingAddressColumns.RemoveAsync(db);
        await db.Database.MigrateAsync();
    }

    [Fact]
    public async Task Backfill_AssignsRootCreationAcrossChains_GuardsCycles_AndLeavesStampsUnbound()
    {
        await using var db = database.CreateContext();
        await db.Database.MigrateAsync(Previous);
        await LaterShippingAddressColumns.AddAsync(db);
        await using var api = await IdentityHttpHost.CreateAsync(database.ConnectionString);
        var user = await api.CreateUserAsync("User");

        // Normal chain: root -> middle -> leaf (the active leaf is the newest token).
        await InsertLegacyTokenAsync(db, user.Id, "chain-root", Origin, replacedBy: "chain-middle", revoked: true);
        await InsertLegacyTokenAsync(db, user.Id, "chain-middle", Origin.AddDays(2), replacedBy: "chain-leaf", revoked: true);
        await InsertLegacyTokenAsync(db, user.Id, "chain-leaf", Origin.AddDays(4));
        // A lone login that never rotated is its own family root.
        await InsertLegacyTokenAsync(db, user.Id, "lone-root", Origin.AddDays(6));
        // Broken chain: the parent was deleted, so the orphan starts its own family; a token
        // replaced by a hash that no longer exists keeps its own root time as well.
        await InsertLegacyTokenAsync(db, user.Id, "orphan", Origin.AddDays(8), replacedBy: "orphan-child", revoked: true);
        await InsertLegacyTokenAsync(db, user.Id, "orphan-child", Origin.AddDays(9));
        await InsertLegacyTokenAsync(db, user.Id, "dangling", Origin.AddDays(10), replacedBy: "missing-successor", revoked: true);
        // A pure cycle has no root: both rows fall back to their own creation time.
        await InsertLegacyTokenAsync(db, user.Id, "cycle-a", Origin.AddDays(11), replacedBy: "cycle-b", revoked: true);
        await InsertLegacyTokenAsync(db, user.Id, "cycle-b", Origin.AddDays(12), replacedBy: "cycle-a", revoked: true);
        // A cycle behind a root: root -> loop-a -> loop-b -> loop-a must terminate via the path guard.
        await InsertLegacyTokenAsync(db, user.Id, "loop-root", Origin.AddDays(13), replacedBy: "loop-a", revoked: true);
        await InsertLegacyTokenAsync(db, user.Id, "loop-a", Origin.AddDays(14), replacedBy: "loop-b", revoked: true);
        await InsertLegacyTokenAsync(db, user.Id, "loop-b", Origin.AddDays(15), replacedBy: "loop-a", revoked: true);

        await db.Database.MigrateAsync(Current);
        Assert.Contains(Current, await db.Database.GetAppliedMigrationsAsync());

        var families = await db.RefreshTokens.AsNoTracking()
            .Where(token => token.UserId == user.Id)
            .ToDictionaryAsync(token => token.TokenHash, token => (token.FamilyCreatedAtUtc, token.SecurityStampHash));
        Assert.Equal(12, families.Count);
        Assert.Equal(Origin, families[Hash("chain-root")].FamilyCreatedAtUtc);
        Assert.Equal(Origin, families[Hash("chain-middle")].FamilyCreatedAtUtc);
        Assert.Equal(Origin, families[Hash("chain-leaf")].FamilyCreatedAtUtc);
        Assert.Equal(Origin.AddDays(6), families[Hash("lone-root")].FamilyCreatedAtUtc);
        Assert.Equal(Origin.AddDays(8), families[Hash("orphan")].FamilyCreatedAtUtc);
        Assert.Equal(Origin.AddDays(8), families[Hash("orphan-child")].FamilyCreatedAtUtc);
        Assert.Equal(Origin.AddDays(10), families[Hash("dangling")].FamilyCreatedAtUtc);
        Assert.Equal(Origin.AddDays(11), families[Hash("cycle-a")].FamilyCreatedAtUtc);
        Assert.Equal(Origin.AddDays(12), families[Hash("cycle-b")].FamilyCreatedAtUtc);
        Assert.Equal(Origin.AddDays(13), families[Hash("loop-root")].FamilyCreatedAtUtc);
        Assert.Equal(Origin.AddDays(13), families[Hash("loop-a")].FamilyCreatedAtUtc);
        Assert.Equal(Origin.AddDays(13), families[Hash("loop-b")].FamilyCreatedAtUtc);
        // Bind-on-first-rotation: no migrated row is bound to a stamp.
        Assert.All(families.Values, family => Assert.Null(family.SecurityStampHash));
        Assert.False(await TemporaryBackfillIndexExistsAsync(db));

        // The additive columns roll back cleanly and the backfill is repeatable.
        await db.Database.MigrateAsync(Previous);
        Assert.DoesNotContain(Current, await db.Database.GetAppliedMigrationsAsync());
        Assert.Equal(12, await CountLegacyRowsAsync(db, user.Id));
        await db.Database.MigrateAsync(Current);
        Assert.Equal(Origin, await db.RefreshTokens.AsNoTracking()
            .Where(token => token.TokenHash == Hash("chain-leaf"))
            .Select(token => token.FamilyCreatedAtUtc).SingleAsync());
    }

    private static string Hash(string name) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(name)));

    // Inserts through the historical column list: the current EF model has columns the previous schema lacks.
    private static Task InsertLegacyTokenAsync(AppDbContext db, string userId, string name, DateTime createdAtUtc,
        string? replacedBy = null, bool revoked = false)
    {
        var replacedByHash = replacedBy is null ? null : Hash(replacedBy);
        DateTime? revokedAtUtc = revoked ? createdAtUtc.AddDays(1) : null;
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "RefreshTokens" ("Id", "UserId", "TokenHash", "CreatedAtUtc", "ExpiresAtUtc", "RevokedAtUtc", "ReplacedByTokenHash")
            VALUES ({Guid.NewGuid()}, {userId}, {Hash(name)}, {createdAtUtc}, {createdAtUtc.AddDays(14)}, {revokedAtUtc}, {replacedByHash})
            """);
    }

    private static async Task<int> CountLegacyRowsAsync(AppDbContext db, string userId)
    {
        await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM \"RefreshTokens\" WHERE \"UserId\" = @userId";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "userId";
        parameter.Value = userId;
        command.Parameters.Add(parameter);
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    private static async Task<bool> TemporaryBackfillIndexExistsAsync(AppDbContext db)
    {
        await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM pg_indexes WHERE indexname = 'IX_RefreshTokens_ReplacedByTokenHash_FamilyBackfill'";
        return Convert.ToInt32(await command.ExecuteScalarAsync()) > 0;
    }
}
