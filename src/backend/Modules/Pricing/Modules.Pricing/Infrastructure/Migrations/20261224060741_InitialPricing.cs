using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TravelBooking.Modules.Pricing.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class InitialPricing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "pricing");

            migrationBuilder.CreateTable(
                name: "AuditEntries",
                schema: "pricing",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    At = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Actor = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Action = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false),
                    Target = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false),
                    Before = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    After = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    CorrelationId = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    ClientAddress = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    UserAgent = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditEntries", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PricingChanges",
                schema: "pricing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<string>(type: "varchar(10)", unicode: false, maxLength: 10, nullable: false),
                    Product = table.Column<string>(type: "varchar(10)", unicode: false, maxLength: 10, nullable: false),
                    Currency = table.Column<string>(type: "char(3)", unicode: false, fixedLength: true, maxLength: 3, nullable: false),
                    Origin = table.Column<string>(type: "char(3)", unicode: false, fixedLength: true, maxLength: 3, nullable: true),
                    Destination = table.Column<string>(type: "char(3)", unicode: false, fixedLength: true, maxLength: 3, nullable: true),
                    Cabin = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: true),
                    MarkupPercent = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: true),
                    MarkupFixed = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: true),
                    ServiceFeePerBooking = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: true),
                    ServiceFeePerPassenger = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: true),
                    RuleId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    BaseVersion = table.Column<int>(type: "int", nullable: true),
                    Status = table.Column<string>(type: "varchar(10)", unicode: false, maxLength: 10, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    RequestedBy = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    RequestedByObjectId = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false),
                    RequestedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false),
                    RequestFingerprint = table.Column<string>(type: "varchar(400)", unicode: false, maxLength: 400, nullable: false),
                    DecidedBy = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    DecidedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    DecisionReason = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Revision = table.Column<int>(type: "int", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PricingChanges", x => x.Id);
                    table.CheckConstraint("CK_PricingChanges_Cabin", "[Cabin] IS NULL OR [Cabin] IN ('Economy', 'PremiumEconomy', 'Business', 'First')");
                    table.CheckConstraint("CK_PricingChanges_Kind", "[Kind] IN ('Create', 'Update', 'Retire')");
                    table.CheckConstraint("CK_PricingChanges_Product", "[Product] IN ('Flight', 'Hotel')");
                    table.CheckConstraint("CK_PricingChanges_Status", "[Status] IN ('Pending', 'Approved', 'Rejected', 'Withdrawn', 'Expired')");
                    table.CheckConstraint("CK_PricingChanges_Terms", "([MarkupPercent] IS NULL AND [MarkupFixed] IS NULL AND [ServiceFeePerBooking] IS NULL AND [ServiceFeePerPassenger] IS NULL) OR ([MarkupPercent] BETWEEN 0 AND 100 AND [MarkupFixed] >= 0 AND [ServiceFeePerBooking] >= 0 AND [ServiceFeePerPassenger] >= 0)");
                });

            migrationBuilder.CreateTable(
                name: "PricingRules",
                schema: "pricing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Version = table.Column<int>(type: "int", nullable: false),
                    Product = table.Column<string>(type: "varchar(10)", unicode: false, maxLength: 10, nullable: false),
                    Currency = table.Column<string>(type: "char(3)", unicode: false, fixedLength: true, maxLength: 3, nullable: false),
                    Origin = table.Column<string>(type: "char(3)", unicode: false, fixedLength: true, maxLength: 3, nullable: true),
                    Destination = table.Column<string>(type: "char(3)", unicode: false, fixedLength: true, maxLength: 3, nullable: true),
                    Cabin = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: true),
                    MarkupPercent = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: false),
                    MarkupFixed = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                    ServiceFeePerBooking = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                    ServiceFeePerPassenger = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                    ActiveSince = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    RetiredAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LastChangeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PricingRules", x => x.Id);
                    table.CheckConstraint("CK_PricingRules_Cabin", "[Cabin] IS NULL OR [Cabin] IN ('Economy', 'PremiumEconomy', 'Business', 'First')");
                    table.CheckConstraint("CK_PricingRules_Product", "[Product] IN ('Flight', 'Hotel')");
                    table.CheckConstraint("CK_PricingRules_Terms", "[MarkupPercent] BETWEEN 0 AND 100 AND [MarkupFixed] >= 0 AND [ServiceFeePerBooking] >= 0 AND [ServiceFeePerPassenger] >= 0");
                });

            migrationBuilder.CreateIndex(
                name: "IX_AuditEntries_At",
                schema: "pricing",
                table: "AuditEntries",
                column: "At");

            migrationBuilder.CreateIndex(
                name: "IX_AuditEntries_Target_At",
                schema: "pricing",
                table: "AuditEntries",
                columns: new[] { "Target", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_PricingChanges_PendingScope",
                schema: "pricing",
                table: "PricingChanges",
                columns: new[] { "Product", "Currency", "Origin", "Destination", "Cabin" },
                unique: true,
                filter: "[Status] = 'Pending'");

            migrationBuilder.CreateIndex(
                name: "IX_PricingChanges_RequestedBy_IdempotencyKey",
                schema: "pricing",
                table: "PricingChanges",
                columns: new[] { "RequestedBy", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PricingChanges_Status_RequestedAt",
                schema: "pricing",
                table: "PricingChanges",
                columns: new[] { "Status", "RequestedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_PricingRules_ActiveScope",
                schema: "pricing",
                table: "PricingRules",
                columns: new[] { "Product", "Currency", "Origin", "Destination", "Cabin" },
                unique: true,
                filter: "[RetiredAt] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PricingRules_ActiveSince_Id",
                schema: "pricing",
                table: "PricingRules",
                columns: new[] { "ActiveSince", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AuditEntries",
                schema: "pricing");

            migrationBuilder.DropTable(
                name: "PricingChanges",
                schema: "pricing");

            migrationBuilder.DropTable(
                name: "PricingRules",
                schema: "pricing");
        }
    }
}
