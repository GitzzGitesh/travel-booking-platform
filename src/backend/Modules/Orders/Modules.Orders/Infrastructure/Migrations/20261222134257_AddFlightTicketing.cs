using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TravelBooking.Modules.Orders.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddFlightTicketing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_FlightOrderItems_Status",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "FulfilmentFailedAt",
                schema: "orders",
                table: "FlightOrderItems",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "NextTicketingLookupAt",
                schema: "orders",
                table: "FlightOrderItems",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SupplierCancelOutcome",
                schema: "orders",
                table: "FlightOrderItems",
                type: "varchar(12)",
                unicode: false,
                maxLength: 12,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "SupplierCancelSettledAt",
                schema: "orders",
                table: "FlightOrderItems",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "SupplierCancelStartedAt",
                schema: "orders",
                table: "FlightOrderItems",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TicketNumbers",
                schema: "orders",
                table: "FlightOrderItems",
                type: "varchar(300)",
                unicode: false,
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "TicketingDeadline",
                schema: "orders",
                table: "FlightOrderItems",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "TicketingDeadlineWarnedAt",
                schema: "orders",
                table: "FlightOrderItems",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "TicketingEscalatedAt",
                schema: "orders",
                table: "FlightOrderItems",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TicketingLookups",
                schema: "orders",
                table: "FlightOrderItems",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "TicketingStartedAt",
                schema: "orders",
                table: "FlightOrderItems",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "TicketsRequired",
                schema: "orders",
                table: "FlightOrderItems",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "IX_FlightOrderItems_Status_NextTicketingLookupAt",
                schema: "orders",
                table: "FlightOrderItems",
                columns: new[] { "Status", "NextTicketingLookupAt" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_FlightOrderItems_Status",
                schema: "orders",
                table: "FlightOrderItems",
                sql: "[Status] IN ('Draft', 'AwaitingPayment', 'Abandoned', 'Booking', 'PendingConfirmation', 'ManualReview', 'Confirmed', 'Failed', 'Cancelled', 'Ticketing', 'Fulfilled', 'FulfilmentFailed')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_FlightOrderItems_Status_NextTicketingLookupAt",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.DropCheckConstraint(
                name: "CK_FlightOrderItems_Status",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.DropColumn(
                name: "FulfilmentFailedAt",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.DropColumn(
                name: "NextTicketingLookupAt",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.DropColumn(
                name: "SupplierCancelOutcome",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.DropColumn(
                name: "SupplierCancelSettledAt",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.DropColumn(
                name: "SupplierCancelStartedAt",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.DropColumn(
                name: "TicketNumbers",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.DropColumn(
                name: "TicketingDeadline",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.DropColumn(
                name: "TicketingDeadlineWarnedAt",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.DropColumn(
                name: "TicketingEscalatedAt",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.DropColumn(
                name: "TicketingLookups",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.DropColumn(
                name: "TicketingStartedAt",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.DropColumn(
                name: "TicketsRequired",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.AddCheckConstraint(
                name: "CK_FlightOrderItems_Status",
                schema: "orders",
                table: "FlightOrderItems",
                sql: "[Status] IN ('Draft', 'AwaitingPayment', 'Abandoned', 'Booking', 'PendingConfirmation', 'ManualReview', 'Confirmed', 'Failed', 'Cancelled')");
        }
    }
}
