using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TravelBooking.Modules.Customers.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAccountLists : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsDefault",
                schema: "customers",
                table: "SavedTravellers",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "AccountDeletionRequests",
                schema: "customers",
                columns: table => new
                {
                    CustomerId = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    RequestedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccountDeletionRequests", x => x.CustomerId);
                });

            migrationBuilder.CreateTable(
                name: "PriceAlerts",
                schema: "customers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerId = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    Origin = table.Column<string>(type: "char(3)", unicode: false, fixedLength: true, maxLength: 3, nullable: false),
                    Destination = table.Column<string>(type: "char(3)", unicode: false, fixedLength: true, maxLength: 3, nullable: false),
                    DepartureDate = table.Column<DateOnly>(type: "date", nullable: false),
                    ReturnDate = table.Column<DateOnly>(type: "date", nullable: true),
                    StartAmount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                    TargetAmount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                    Currency = table.Column<string>(type: "char(3)", unicode: false, fixedLength: true, maxLength: 3, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PriceAlerts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ReadNotices",
                schema: "customers",
                columns: table => new
                {
                    CustomerId = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    NoticeKey = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false),
                    ReadAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReadNotices", x => new { x.CustomerId, x.NoticeKey });
                });

            migrationBuilder.CreateTable(
                name: "SignedInDevices",
                schema: "customers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerId = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    Name = table.Column<string>(type: "varchar(60)", unicode: false, maxLength: 60, nullable: false),
                    SignedInAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LastSeenAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SignedInDevices", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "WishlistItems",
                schema: "customers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerId = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    Product = table.Column<string>(type: "varchar(10)", unicode: false, maxLength: 10, nullable: false),
                    MatchKey = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Title = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    Detail = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Search = table.Column<string>(type: "varchar(300)", unicode: false, maxLength: 300, nullable: false),
                    PriceAmount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                    PriceCurrency = table.Column<string>(type: "char(3)", unicode: false, fixedLength: true, maxLength: 3, nullable: false),
                    SavedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WishlistItems", x => x.Id);
                    table.CheckConstraint("CK_WishlistItems_Product", "[Product] IN ('Flight','Hotel')");
                });

            migrationBuilder.CreateIndex(
                name: "IX_SavedTravellers_CustomerId_Default",
                schema: "customers",
                table: "SavedTravellers",
                column: "CustomerId",
                unique: true,
                filter: "[IsDefault] = 1");

            migrationBuilder.CreateIndex(
                name: "IX_PriceAlerts_CustomerId_Origin_Destination_DepartureDate_ReturnDate",
                schema: "customers",
                table: "PriceAlerts",
                columns: new[] { "CustomerId", "Origin", "Destination", "DepartureDate", "ReturnDate" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SignedInDevices_CustomerId_SignedInAt",
                schema: "customers",
                table: "SignedInDevices",
                columns: new[] { "CustomerId", "SignedInAt" });

            migrationBuilder.CreateIndex(
                name: "IX_WishlistItems_CustomerId_Product_MatchKey",
                schema: "customers",
                table: "WishlistItems",
                columns: new[] { "CustomerId", "Product", "MatchKey" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AccountDeletionRequests",
                schema: "customers");

            migrationBuilder.DropTable(
                name: "PriceAlerts",
                schema: "customers");

            migrationBuilder.DropTable(
                name: "ReadNotices",
                schema: "customers");

            migrationBuilder.DropTable(
                name: "SignedInDevices",
                schema: "customers");

            migrationBuilder.DropTable(
                name: "WishlistItems",
                schema: "customers");

            migrationBuilder.DropIndex(
                name: "IX_SavedTravellers_CustomerId_Default",
                schema: "customers",
                table: "SavedTravellers");

            migrationBuilder.DropColumn(
                name: "IsDefault",
                schema: "customers",
                table: "SavedTravellers");
        }
    }
}
