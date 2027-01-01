using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TravelBooking.Modules.Orders.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddItemPromoDiscount : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_FlightOrderItems_PriceBreakdown",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.AddColumn<decimal>(
                name: "DiscountAmount",
                schema: "orders",
                table: "FlightOrderItems",
                type: "decimal(19,4)",
                precision: 19,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "PromoCode",
                schema: "orders",
                table: "FlightOrderItems",
                type: "varchar(20)",
                unicode: false,
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PromoRedemptionId",
                schema: "orders",
                table: "FlightOrderItems",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_FlightOrderItems_Discount",
                schema: "orders",
                table: "FlightOrderItems",
                sql: "([DiscountAmount] = 0 AND [PromoCode] IS NULL AND [PromoRedemptionId] IS NULL) OR ([DiscountAmount] > 0 AND [AgreedAmount] > 0 AND [PromoCode] IS NOT NULL AND [PromoRedemptionId] IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_FlightOrderItems_PriceBreakdown",
                schema: "orders",
                table: "FlightOrderItems",
                sql: "[AgreedAmount] = [SupplierPriceAmount] + [MarkupAmount] + [ServiceFeeAmount] - [DiscountAmount] AND [MarkupAmount] >= 0 AND [ServiceFeeAmount] >= 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_FlightOrderItems_Discount",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.DropCheckConstraint(
                name: "CK_FlightOrderItems_PriceBreakdown",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.DropColumn(
                name: "DiscountAmount",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.DropColumn(
                name: "PromoCode",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.DropColumn(
                name: "PromoRedemptionId",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.AddCheckConstraint(
                name: "CK_FlightOrderItems_PriceBreakdown",
                schema: "orders",
                table: "FlightOrderItems",
                sql: "[AgreedAmount] = [SupplierPriceAmount] + [MarkupAmount] + [ServiceFeeAmount] AND [MarkupAmount] >= 0 AND [ServiceFeeAmount] >= 0");
        }
    }
}
