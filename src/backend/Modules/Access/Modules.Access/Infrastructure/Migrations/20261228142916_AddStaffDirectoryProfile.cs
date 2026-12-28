using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TravelBooking.Modules.Access.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddStaffDirectoryProfile : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AmadeusSign",
                schema: "access",
                table: "StaffMembers",
                type: "varchar(8)",
                unicode: false,
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DisplayName",
                schema: "access",
                table: "StaffMembers",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Email",
                schema: "access",
                table: "StaffMembers",
                type: "nvarchar(254)",
                maxLength: 254,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ProfileUpdatedAt",
                schema: "access",
                table: "StaffMembers",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                schema: "access",
                table: "StaffMembers",
                type: "rowversion",
                rowVersion: true,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_StaffMembers_AmadeusSign",
                schema: "access",
                table: "StaffMembers",
                column: "AmadeusSign",
                unique: true,
                filter: "[AmadeusSign] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_StaffMembers_AmadeusSign",
                schema: "access",
                table: "StaffMembers");

            migrationBuilder.DropColumn(
                name: "AmadeusSign",
                schema: "access",
                table: "StaffMembers");

            migrationBuilder.DropColumn(
                name: "DisplayName",
                schema: "access",
                table: "StaffMembers");

            migrationBuilder.DropColumn(
                name: "Email",
                schema: "access",
                table: "StaffMembers");

            migrationBuilder.DropColumn(
                name: "ProfileUpdatedAt",
                schema: "access",
                table: "StaffMembers");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                schema: "access",
                table: "StaffMembers");
        }
    }
}
