using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TransLog.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class Part7a : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CategoriesJson",
                table: "CaptureTypeVersions",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "CategoriesJson",
                table: "CaptureTypes",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Category",
                table: "Captures",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CategorySuggestion",
                table: "Captures",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PhotoChecksJson",
                table: "Captures",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ReplacedByCaptureId",
                table: "Captures",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RetakeOfCaptureId",
                table: "Captures",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "PhotoChecks",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CompanyId = table.Column<int>(type: "int", nullable: false),
                    TypeKey = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    Question = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    AskRetake = table.Column<bool>(type: "bit", nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedByUserId = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PhotoChecks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PhotoChecks_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Captures_CompanyId_CaptureTypeId_Category",
                table: "Captures",
                columns: new[] { "CompanyId", "CaptureTypeId", "Category" });

            migrationBuilder.CreateIndex(
                name: "IX_PhotoChecks_CompanyId_TypeKey",
                table: "PhotoChecks",
                columns: new[] { "CompanyId", "TypeKey" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PhotoChecks");

            migrationBuilder.DropIndex(
                name: "IX_Captures_CompanyId_CaptureTypeId_Category",
                table: "Captures");

            migrationBuilder.DropColumn(
                name: "CategoriesJson",
                table: "CaptureTypeVersions");

            migrationBuilder.DropColumn(
                name: "CategoriesJson",
                table: "CaptureTypes");

            migrationBuilder.DropColumn(
                name: "Category",
                table: "Captures");

            migrationBuilder.DropColumn(
                name: "CategorySuggestion",
                table: "Captures");

            migrationBuilder.DropColumn(
                name: "PhotoChecksJson",
                table: "Captures");

            migrationBuilder.DropColumn(
                name: "ReplacedByCaptureId",
                table: "Captures");

            migrationBuilder.DropColumn(
                name: "RetakeOfCaptureId",
                table: "Captures");
        }
    }
}
