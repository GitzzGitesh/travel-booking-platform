using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TravelBooking.Modules.Flights.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddExpiredSelectionCleanup : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "KeptForOrder",
                schema: "flights",
                table: "SelectedOffers",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "JobLeases",
                schema: "flights",
                columns: table => new
                {
                    Name = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false),
                    Owner = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    LeaseUntil = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JobLeases", x => x.Name);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SelectedOffers_OfferExpiresAt",
                schema: "flights",
                table: "SelectedOffers",
                column: "OfferExpiresAt",
                filter: "[KeptForOrder] = 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "JobLeases",
                schema: "flights");

            migrationBuilder.DropIndex(
                name: "IX_SelectedOffers_OfferExpiresAt",
                schema: "flights",
                table: "SelectedOffers");

            migrationBuilder.DropColumn(
                name: "KeptForOrder",
                schema: "flights",
                table: "SelectedOffers");
        }
    }
}
