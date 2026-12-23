using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlazorShop.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPaymentEventAttention : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "ProcessingOutcome",
                table: "PaymentProviderEvents",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(16)",
                oldMaxLength: 16);

            migrationBuilder.AddColumn<string>(
                name: "ResolutionNote",
                table: "PaymentProviderEvents",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ResolvedByUserId",
                table: "PaymentProviderEvents",
                type: "character varying(450)",
                maxLength: 450,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ResolvedOn",
                table: "PaymentProviderEvents",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Never silently discard payment-attention evidence or operator resolution notes during
            // schema rollback: narrowing the column would also fail for 'RequiresAttention' rows.
            migrationBuilder.Sql("""
                LOCK TABLE "PaymentProviderEvents" IN ACCESS EXCLUSIVE MODE;
                DO $rollback$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM "PaymentProviderEvents"
                        WHERE "ProcessingOutcome" = 'RequiresAttention'
                            OR "ResolvedOn" IS NOT NULL
                            OR "ResolvedByUserId" IS NOT NULL
                            OR "ResolutionNote" IS NOT NULL) THEN
                        RAISE EXCEPTION 'Payment provider events hold payment-attention records or resolution notes; preserve them before an approved schema rollback.';
                    END IF;
                END
                $rollback$;
                """);

            migrationBuilder.DropColumn(
                name: "ResolutionNote",
                table: "PaymentProviderEvents");

            migrationBuilder.DropColumn(
                name: "ResolvedByUserId",
                table: "PaymentProviderEvents");

            migrationBuilder.DropColumn(
                name: "ResolvedOn",
                table: "PaymentProviderEvents");

            migrationBuilder.AlterColumn<string>(
                name: "ProcessingOutcome",
                table: "PaymentProviderEvents",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(32)",
                oldMaxLength: 32);
        }
    }
}
