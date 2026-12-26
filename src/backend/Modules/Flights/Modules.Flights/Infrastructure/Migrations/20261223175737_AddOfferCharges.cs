using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TravelBooking.Modules.Flights.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddOfferCharges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ChargesJson",
                schema: "flights",
                table: "SelectedOffers",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "QuotedChargesJson",
                schema: "flights",
                table: "SelectedOffers",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "SelectedCustomerTotalAmount",
                schema: "flights",
                table: "SelectedOffers",
                type: "decimal(19,4)",
                precision: 19,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            // Rows selected before charges were kept have none (ChargesJson NULL reads as zero, ADR 0038): their customer
            // total as selected is their supplier total.
            migrationBuilder.Sql("UPDATE [flights].[SelectedOffers] SET [SelectedCustomerTotalAmount] = [TotalAmount];");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ChargesJson",
                schema: "flights",
                table: "SelectedOffers");

            migrationBuilder.DropColumn(
                name: "QuotedChargesJson",
                schema: "flights",
                table: "SelectedOffers");

            migrationBuilder.DropColumn(
                name: "SelectedCustomerTotalAmount",
                schema: "flights",
                table: "SelectedOffers");
        }
    }
}
