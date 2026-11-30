using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TransLog.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class Part9g : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Address",
                table: "Notes",
                type: "nvarchar(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "AddressAt",
                table: "Notes",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AddressSource",
                table: "Notes",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "AddressTries",
                table: "Notes",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "Address",
                table: "NoteAnswers",
                type: "nvarchar(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "AddressAt",
                table: "NoteAnswers",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AddressSource",
                table: "NoteAnswers",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "AddressTries",
                table: "NoteAnswers",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "Address",
                table: "CaptureImages",
                type: "nvarchar(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "AddressAt",
                table: "CaptureImages",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AddressSource",
                table: "CaptureImages",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "AddressTries",
                table: "CaptureImages",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "KnownPlaces",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Latitude = table.Column<decimal>(type: "decimal(9,6)", precision: 9, scale: 6, nullable: false),
                    Longitude = table.Column<decimal>(type: "decimal(9,6)", precision: 9, scale: 6, nullable: false),
                    Address = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    Source = table.Column<int>(type: "int", nullable: false),
                    Approximate = table.Column<bool>(type: "bit", nullable: false),
                    FoundAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KnownPlaces", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Notes_AddressWaiting",
                table: "Notes",
                column: "AddressAt",
                filter: "[Address] IS NULL AND [Latitude] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_NoteAnswers_AddressWaiting",
                table: "NoteAnswers",
                column: "AddressAt",
                filter: "[Address] IS NULL AND [Latitude] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CaptureImages_AddressWaiting",
                table: "CaptureImages",
                column: "AddressAt",
                filter: "[Address] IS NULL AND [Latitude] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_KnownPlaces_Latitude_Longitude",
                table: "KnownPlaces",
                columns: new[] { "Latitude", "Longitude" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "KnownPlaces");

            migrationBuilder.DropIndex(
                name: "IX_Notes_AddressWaiting",
                table: "Notes");

            migrationBuilder.DropIndex(
                name: "IX_NoteAnswers_AddressWaiting",
                table: "NoteAnswers");

            migrationBuilder.DropIndex(
                name: "IX_CaptureImages_AddressWaiting",
                table: "CaptureImages");

            migrationBuilder.DropColumn(
                name: "Address",
                table: "Notes");

            migrationBuilder.DropColumn(
                name: "AddressAt",
                table: "Notes");

            migrationBuilder.DropColumn(
                name: "AddressSource",
                table: "Notes");

            migrationBuilder.DropColumn(
                name: "AddressTries",
                table: "Notes");

            migrationBuilder.DropColumn(
                name: "Address",
                table: "NoteAnswers");

            migrationBuilder.DropColumn(
                name: "AddressAt",
                table: "NoteAnswers");

            migrationBuilder.DropColumn(
                name: "AddressSource",
                table: "NoteAnswers");

            migrationBuilder.DropColumn(
                name: "AddressTries",
                table: "NoteAnswers");

            migrationBuilder.DropColumn(
                name: "Address",
                table: "CaptureImages");

            migrationBuilder.DropColumn(
                name: "AddressAt",
                table: "CaptureImages");

            migrationBuilder.DropColumn(
                name: "AddressSource",
                table: "CaptureImages");

            migrationBuilder.DropColumn(
                name: "AddressTries",
                table: "CaptureImages");
        }
    }
}
