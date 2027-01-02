using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TravelBooking.Modules.Hotels.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddExpiredSelectionCleanup : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "KeptForOrder",
                schema: "hotels",
                table: "Selections",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "JobLeases",
                schema: "hotels",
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
                name: "IX_Selections_OfferExpiresAt",
                schema: "hotels",
                table: "Selections",
                column: "OfferExpiresAt",
                filter: "[KeptForOrder] = 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "JobLeases",
                schema: "hotels");

            migrationBuilder.DropIndex(
                name: "IX_Selections_OfferExpiresAt",
                schema: "hotels",
                table: "Selections");

            migrationBuilder.DropColumn(
                name: "KeptForOrder",
                schema: "hotels",
                table: "Selections");
        }
    }
}
