using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TravelBooking.Modules.Payments.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddOutboxDeadLetterIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_OutboxMessages_FailedAt_Id",
                schema: "payments",
                table: "OutboxMessages",
                columns: new[] { "FailedAt", "Id" },
                filter: "[FailedAt] IS NOT NULL AND [ProcessedAt] IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_OutboxMessages_FailedAt_Id",
                schema: "payments",
                table: "OutboxMessages");
        }
    }
}
