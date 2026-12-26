using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TravelBooking.Modules.Hotels.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddSelectionCharges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ChargesJson",
                schema: "hotels",
                table: "Selections",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "QuotedChargesJson",
                schema: "hotels",
                table: "Selections",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "SelectedCustomerTotalAmount",
                schema: "hotels",
                table: "Selections",
                type: "decimal(19,4)",
                precision: 19,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            // Rows selected before charges were kept have none (ChargesJson NULL reads as zero, ADR 0038): their customer
            // total as selected is their supplier total.
            migrationBuilder.Sql("UPDATE [hotels].[Selections] SET [SelectedCustomerTotalAmount] = [TotalAmount];");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ChargesJson",
                schema: "hotels",
                table: "Selections");

            migrationBuilder.DropColumn(
                name: "QuotedChargesJson",
                schema: "hotels",
                table: "Selections");

            migrationBuilder.DropColumn(
                name: "SelectedCustomerTotalAmount",
                schema: "hotels",
                table: "Selections");
        }
    }
}
