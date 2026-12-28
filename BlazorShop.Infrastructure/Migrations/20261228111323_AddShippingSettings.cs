using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlazorShop.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddShippingSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "FreeShippingThreshold",
                table: "AdminSettings",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true,
                defaultValue: 100.00m);

            migrationBuilder.AddColumn<decimal>(
                name: "StandardShippingFee",
                table: "AdminSettings",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 4.99m);

            migrationBuilder.AddCheckConstraint(
                name: "CK_AdminSettings_FreeShippingThreshold_Positive",
                table: "AdminSettings",
                sql: "\"FreeShippingThreshold\" IS NULL OR \"FreeShippingThreshold\" > 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AdminSettings_StandardShippingFee_NonNegative",
                table: "AdminSettings",
                sql: "\"StandardShippingFee\" >= 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_AdminSettings_FreeShippingThreshold_Positive",
                table: "AdminSettings");

            migrationBuilder.DropCheckConstraint(
                name: "CK_AdminSettings_StandardShippingFee_NonNegative",
                table: "AdminSettings");

            migrationBuilder.DropColumn(
                name: "FreeShippingThreshold",
                table: "AdminSettings");

            migrationBuilder.DropColumn(
                name: "StandardShippingFee",
                table: "AdminSettings");
        }
    }
}
