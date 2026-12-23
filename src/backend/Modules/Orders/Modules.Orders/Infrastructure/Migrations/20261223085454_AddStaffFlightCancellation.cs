using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TravelBooking.Modules.Orders.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddStaffFlightCancellation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_RefundCases_Status",
                schema: "orders",
                table: "RefundCases");

            migrationBuilder.DropCheckConstraint(
                name: "CK_FlightOrderItems_Status",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ReadyAt",
                schema: "orders",
                table: "RefundCases",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StatedBy",
                schema: "orders",
                table: "RefundCases",
                type: "varchar(64)",
                unicode: false,
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StatedByAccount",
                schema: "orders",
                table: "RefundCases",
                type: "varchar(128)",
                unicode: false,
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StatementFingerprint",
                schema: "orders",
                table: "RefundCases",
                type: "varchar(1200)",
                unicode: false,
                maxLength: 1200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StatementKey",
                schema: "orders",
                table: "RefundCases",
                type: "varchar(100)",
                unicode: false,
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CancellationEscalatedAt",
                schema: "orders",
                table: "FlightOrderItems",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CancellationRequestedAt",
                schema: "orders",
                table: "FlightOrderItems",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LateTicketsSeenAt",
                schema: "orders",
                table: "FlightOrderItems",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SupplierCancellationKind",
                schema: "orders",
                table: "FlightOrderItems",
                type: "varchar(20)",
                unicode: false,
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "SupplierRefundAmount",
                schema: "orders",
                table: "FlightOrderItems",
                type: "decimal(19,4)",
                precision: 19,
                scale: 4,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_RefundCases_Status",
                schema: "orders",
                table: "RefundCases",
                sql: "[Status] IN ('AwaitingSupplier', 'PendingApproval', 'Approved', 'Rejected', 'Refunded', 'RefundFailed', 'NoRefund')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_FlightOrderItems_Status",
                schema: "orders",
                table: "FlightOrderItems",
                sql: "[Status] IN ('Draft', 'AwaitingPayment', 'Abandoned', 'Booking', 'PendingConfirmation', 'ManualReview', 'Confirmed', 'Failed', 'Cancelled', 'Ticketing', 'Fulfilled', 'FulfilmentFailed', 'CancellationPending')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_RefundCases_Status",
                schema: "orders",
                table: "RefundCases");

            migrationBuilder.DropCheckConstraint(
                name: "CK_FlightOrderItems_Status",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.DropColumn(
                name: "ReadyAt",
                schema: "orders",
                table: "RefundCases");

            migrationBuilder.DropColumn(
                name: "StatedBy",
                schema: "orders",
                table: "RefundCases");

            migrationBuilder.DropColumn(
                name: "StatedByAccount",
                schema: "orders",
                table: "RefundCases");

            migrationBuilder.DropColumn(
                name: "StatementFingerprint",
                schema: "orders",
                table: "RefundCases");

            migrationBuilder.DropColumn(
                name: "StatementKey",
                schema: "orders",
                table: "RefundCases");

            migrationBuilder.DropColumn(
                name: "CancellationEscalatedAt",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.DropColumn(
                name: "CancellationRequestedAt",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.DropColumn(
                name: "LateTicketsSeenAt",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.DropColumn(
                name: "SupplierCancellationKind",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.DropColumn(
                name: "SupplierRefundAmount",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.AddCheckConstraint(
                name: "CK_RefundCases_Status",
                schema: "orders",
                table: "RefundCases",
                sql: "[Status] IN ('PendingApproval', 'Approved', 'Rejected', 'Refunded', 'RefundFailed', 'NoRefund')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_FlightOrderItems_Status",
                schema: "orders",
                table: "FlightOrderItems",
                sql: "[Status] IN ('Draft', 'AwaitingPayment', 'Abandoned', 'Booking', 'PendingConfirmation', 'ManualReview', 'Confirmed', 'Failed', 'Cancelled', 'Ticketing', 'Fulfilled', 'FulfilmentFailed')");
        }
    }
}
