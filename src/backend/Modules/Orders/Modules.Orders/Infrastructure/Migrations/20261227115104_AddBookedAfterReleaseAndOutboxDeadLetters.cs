using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TravelBooking.Modules.Orders.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddBookedAfterReleaseAndOutboxDeadLetters : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "BookedAfterReleaseAt",
                schema: "orders",
                table: "FlightOrderItems",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_OutboxMessages_FailedAt_Id",
                schema: "orders",
                table: "OutboxMessages",
                columns: new[] { "FailedAt", "Id" },
                filter: "[FailedAt] IS NOT NULL AND [ProcessedAt] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_FlightOrderItems_BookedAfterReleaseAt",
                schema: "orders",
                table: "FlightOrderItems",
                column: "BookedAfterReleaseAt",
                filter: "[BookedAfterReleaseAt] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_OutboxMessages_FailedAt_Id",
                schema: "orders",
                table: "OutboxMessages");

            migrationBuilder.DropIndex(
                name: "IX_FlightOrderItems_BookedAfterReleaseAt",
                schema: "orders",
                table: "FlightOrderItems");

            migrationBuilder.DropColumn(
                name: "BookedAfterReleaseAt",
                schema: "orders",
                table: "FlightOrderItems");
        }
    }
}
