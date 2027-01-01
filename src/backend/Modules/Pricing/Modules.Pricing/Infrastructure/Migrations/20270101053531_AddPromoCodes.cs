using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TravelBooking.Modules.Pricing.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPromoCodes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PromoCodes",
                schema: "pricing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Code = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    Product = table.Column<string>(type: "varchar(10)", unicode: false, maxLength: 10, nullable: false),
                    Currency = table.Column<string>(type: "char(3)", unicode: false, fixedLength: true, maxLength: 3, nullable: false),
                    Kind = table.Column<string>(type: "varchar(10)", unicode: false, maxLength: 10, nullable: false),
                    Value = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                    MaxDiscount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: true),
                    MinimumSpend = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: true),
                    ValidFrom = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ValidUntil = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    MaxUses = table.Column<int>(type: "int", nullable: false),
                    MaxUsesPerCustomer = table.Column<int>(type: "int", nullable: false),
                    UsesHeld = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<string>(type: "varchar(10)", unicode: false, maxLength: 10, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ProposedBy = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    ProposedByObjectId = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false),
                    ProposedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false),
                    RequestFingerprint = table.Column<string>(type: "varchar(400)", unicode: false, maxLength: 400, nullable: false),
                    DecidedBy = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    DecidedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    DecisionReason = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    RetiredBy = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    RetiredAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Revision = table.Column<int>(type: "int", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PromoCodes", x => x.Id);
                    table.CheckConstraint("CK_PromoCodes_Product", "[Product] IN ('Any', 'Flight', 'Hotel')");
                    table.CheckConstraint("CK_PromoCodes_Status", "[Status] IN ('Proposed', 'Active', 'Rejected', 'Withdrawn', 'Lapsed', 'Retired')");
                    table.CheckConstraint("CK_PromoCodes_Terms", "(([Kind] = 'Percent' AND [Value] BETWEEN 0.01 AND 99.99 AND ([MaxDiscount] IS NULL OR [MaxDiscount] > 0)) OR ([Kind] = 'Fixed' AND [Value] > 0 AND [MaxDiscount] IS NULL)) AND ([MinimumSpend] IS NULL OR [MinimumSpend] > 0) AND [ValidFrom] < [ValidUntil]");
                    table.CheckConstraint("CK_PromoCodes_Uses", "[UsesHeld] >= 0 AND [MaxUses] >= 1 AND [MaxUsesPerCustomer] BETWEEN 1 AND [MaxUses]");
                });

            migrationBuilder.CreateTable(
                name: "PromoRedemptions",
                schema: "pricing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PromoCodeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    OrderRevision = table.Column<int>(type: "int", nullable: false),
                    DiscountAmount = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                    Currency = table.Column<string>(type: "char(3)", unicode: false, fixedLength: true, maxLength: 3, nullable: false),
                    Status = table.Column<string>(type: "varchar(10)", unicode: false, maxLength: 10, nullable: false),
                    ReservedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    SettledAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PromoRedemptions", x => x.Id);
                    table.CheckConstraint("CK_PromoRedemptions_Discount", "[DiscountAmount] > 0");
                    table.CheckConstraint("CK_PromoRedemptions_Status", "[Status] IN ('Reserved', 'Redeemed', 'Released')");
                    table.ForeignKey(
                        name: "FK_PromoRedemptions_PromoCodes_PromoCodeId",
                        column: x => x.PromoCodeId,
                        principalSchema: "pricing",
                        principalTable: "PromoCodes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PromoCodes_LiveCode",
                schema: "pricing",
                table: "PromoCodes",
                column: "Code",
                unique: true,
                filter: "[Status] IN ('Proposed', 'Active')");

            migrationBuilder.CreateIndex(
                name: "IX_PromoCodes_ProposedBy_IdempotencyKey",
                schema: "pricing",
                table: "PromoCodes",
                columns: new[] { "ProposedBy", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PromoCodes_Status_ProposedAt",
                schema: "pricing",
                table: "PromoCodes",
                columns: new[] { "Status", "ProposedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_PromoRedemptions_HeldOrder",
                schema: "pricing",
                table: "PromoRedemptions",
                column: "OrderId",
                unique: true,
                filter: "[Status] <> 'Released'");

            migrationBuilder.CreateIndex(
                name: "IX_PromoRedemptions_PromoCodeId_CustomerId_Status",
                schema: "pricing",
                table: "PromoRedemptions",
                columns: new[] { "PromoCodeId", "CustomerId", "Status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PromoRedemptions",
                schema: "pricing");

            migrationBuilder.DropTable(
                name: "PromoCodes",
                schema: "pricing");
        }
    }
}
