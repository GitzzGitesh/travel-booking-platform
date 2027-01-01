using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TravelBooking.Modules.Customers.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddOptionalTravellerAndInvoiceDetails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "InvoiceAddress",
                schema: "customers",
                table: "TravellerSets",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "InvoiceCompany",
                schema: "customers",
                table: "TravellerSets",
                type: "nvarchar(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "InvoiceRegion",
                schema: "customers",
                table: "TravellerSets",
                type: "nvarchar(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "InvoiceTaxId",
                schema: "customers",
                table: "TravellerSets",
                type: "varchar(30)",
                unicode: false,
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FrequentFlyerAirline",
                schema: "customers",
                table: "Travellers",
                type: "varchar(2)",
                unicode: false,
                maxLength: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FrequentFlyerNumber",
                schema: "customers",
                table: "Travellers",
                type: "varchar(20)",
                unicode: false,
                maxLength: 20,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "InvoiceAddress",
                schema: "customers",
                table: "TravellerSets");

            migrationBuilder.DropColumn(
                name: "InvoiceCompany",
                schema: "customers",
                table: "TravellerSets");

            migrationBuilder.DropColumn(
                name: "InvoiceRegion",
                schema: "customers",
                table: "TravellerSets");

            migrationBuilder.DropColumn(
                name: "InvoiceTaxId",
                schema: "customers",
                table: "TravellerSets");

            migrationBuilder.DropColumn(
                name: "FrequentFlyerAirline",
                schema: "customers",
                table: "Travellers");

            migrationBuilder.DropColumn(
                name: "FrequentFlyerNumber",
                schema: "customers",
                table: "Travellers");
        }
    }
}
