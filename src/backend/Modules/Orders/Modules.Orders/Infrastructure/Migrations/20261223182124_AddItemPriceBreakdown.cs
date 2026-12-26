using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TravelBooking.Modules.Orders.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddItemPriceBreakdown : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "MarkupAmount",
                schema: "orders",
                table: "FlightOrderItems",
                type: "decimal(19,4)",
                precision: 19,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<Guid>(
                name: "PricingRuleId",
                schema: "orders",
                table: "FlightOrderItems",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PricingRuleVersion",
                schema: "orders",
                table: "FlightOrderItems",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ServiceFeeAmount",
                schema: "orders",
                table: "FlightOrderItems",
                type: "decimal(19,4)",
                precision: 19,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "SupplierPriceAmount",
                schema: "orders",
                table: "FlightOrderItems",
                type: "decimal(19,4)",
                precision: 19,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            // ADR 0038: items from before it had no markup and no fee, so their supplier price is the agreed one. Backfilled
            // before the check, which every row must then meet.
            migrationBuilder.Sql("UPDATE [orders].[FlightOrderItems] SET [SupplierPriceAmount] = [AgreedAmount];");

            migrationBuilder.AddCheckConstraint(
                name: "CK_FlightOrderItems_PriceBreakdown",
                schema: "orders",
                table: "FlightOrderItems",
                sql: "[AgreedAmount] = [SupplierPriceAmount] + [MarkupAmount] + [ServiceFeeAmount] AND [MarkupAmount] >= 0 AND [ServiceFeeAmount] >= 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_FlightOrderItems_PriceBreakdown",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.DropColumn(
                name: "MarkupAmount",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.DropColumn(
                name: "PricingRuleId",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.DropColumn(
                name: "PricingRuleVersion",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.DropColumn(
                name: "ServiceFeeAmount",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.DropColumn(
                name: "SupplierPriceAmount",
                schema: "orders",
                table: "FlightOrderItems");
        }
    }
}
