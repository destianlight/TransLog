using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TransLog.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class Part6a : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "RejectReason",
                table: "Captures",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReviewNote",
                table: "Captures",
                type: "nvarchar(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ReviewedAt",
                table: "Captures",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ReviewedByUserId",
                table: "Captures",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TypeChosenByUserId",
                table: "Captures",
                type: "int",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Captures_CompanyId_Status_ReceivedAt",
                table: "Captures",
                columns: new[] { "CompanyId", "Status", "ReceivedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Captures_CompanyId_Status_ReceivedAt",
                table: "Captures");

            migrationBuilder.DropColumn(
                name: "RejectReason",
                table: "Captures");

            migrationBuilder.DropColumn(
                name: "ReviewNote",
                table: "Captures");

            migrationBuilder.DropColumn(
                name: "ReviewedAt",
                table: "Captures");

            migrationBuilder.DropColumn(
                name: "ReviewedByUserId",
                table: "Captures");

            migrationBuilder.DropColumn(
                name: "TypeChosenByUserId",
                table: "Captures");
        }
    }
}
