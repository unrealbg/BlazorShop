using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlazorShop.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddRefreshTokenFamilyBounds : Migration
    {
        // A family is a rotation chain: parent."ReplacedByTokenHash" = child."TokenHash".
        // The walk starts at roots (tokens no other token was replaced by) and moves forward,
        // so every token is reached once per root. The path array stops cycles and the depth
        // cap bounds corrupt or pathological chains. A token reached from several roots keeps
        // the earliest root time (the shortest remaining absolute lifetime).
        private const int MaximumFamilyDepth = 10000;

        private static readonly string BackfillFamilyCreatedAtSql = $"""
            WITH RECURSIVE lineage AS (
                SELECT root."Id" AS "NodeId",
                       root."ReplacedByTokenHash" AS "NextHash",
                       root."CreatedAtUtc" AS "FamilyCreatedAtUtc",
                       1 AS "Depth",
                       ARRAY[root."Id"] AS "Path"
                FROM "RefreshTokens" root
                WHERE NOT EXISTS (
                    SELECT 1 FROM "RefreshTokens" parent
                    WHERE parent."ReplacedByTokenHash" = root."TokenHash")
                UNION ALL
                SELECT child."Id",
                       child."ReplacedByTokenHash",
                       lineage."FamilyCreatedAtUtc",
                       lineage."Depth" + 1,
                       lineage."Path" || child."Id"
                FROM lineage
                JOIN "RefreshTokens" child ON child."TokenHash" = lineage."NextHash"
                WHERE lineage."Depth" < {MaximumFamilyDepth}
                  AND NOT child."Id" = ANY(lineage."Path")
            )
            UPDATE "RefreshTokens" token
            SET "FamilyCreatedAtUtc" = family."FamilyCreatedAtUtc"
            FROM (
                SELECT "NodeId", MIN("FamilyCreatedAtUtc") AS "FamilyCreatedAtUtc"
                FROM lineage
                GROUP BY "NodeId"
            ) family
            WHERE token."Id" = family."NodeId";
            """;

        // Tokens no root reaches (a cycle without a root, or beyond the depth cap) fall back
        // to their own creation time.
        private const string FallbackFamilyCreatedAtSql = """
            UPDATE "RefreshTokens"
            SET "FamilyCreatedAtUtc" = "CreatedAtUtc"
            WHERE "FamilyCreatedAtUtc" IS NULL;
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "FamilyCreatedAtUtc",
                table: "RefreshTokens",
                type: "timestamp with time zone",
                nullable: true);

            // Existing tokens stay unbound (NULL) and are bound on their first rotation.
            migrationBuilder.AddColumn<string>(
                name: "SecurityStampHash",
                table: "RefreshTokens",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            // Temporary lookup index for the root/parent probe; dropped after the backfill.
            migrationBuilder.Sql("""
                CREATE INDEX "IX_RefreshTokens_ReplacedByTokenHash_FamilyBackfill"
                    ON "RefreshTokens" ("ReplacedByTokenHash");
                """);
            migrationBuilder.Sql(BackfillFamilyCreatedAtSql);
            migrationBuilder.Sql(FallbackFamilyCreatedAtSql);
            migrationBuilder.Sql("""
                DROP INDEX "IX_RefreshTokens_ReplacedByTokenHash_FamilyBackfill";
                """);

            migrationBuilder.AlterColumn<DateTime>(
                name: "FamilyCreatedAtUtc",
                table: "RefreshTokens",
                type: "timestamp with time zone",
                nullable: false,
                oldClrType: typeof(DateTime),
                oldType: "timestamp with time zone",
                oldNullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FamilyCreatedAtUtc",
                table: "RefreshTokens");

            migrationBuilder.DropColumn(
                name: "SecurityStampHash",
                table: "RefreshTokens");
        }
    }
}
