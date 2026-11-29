using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TransLog.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class Part9b2 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "DriverAnswer",
                table: "NoteAttachments",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "DriverAnsweredAt",
                table: "NoteAttachments",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RetakeOfId",
                table: "NoteAttachments",
                type: "int",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_NoteAttachments_RetakeOfId",
                table: "NoteAttachments",
                column: "RetakeOfId",
                unique: true,
                filter: "[RetakeOfId] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_NoteAttachments_RetakeOfId",
                table: "NoteAttachments");

            migrationBuilder.DropColumn(
                name: "DriverAnswer",
                table: "NoteAttachments");

            migrationBuilder.DropColumn(
                name: "DriverAnsweredAt",
                table: "NoteAttachments");

            migrationBuilder.DropColumn(
                name: "RetakeOfId",
                table: "NoteAttachments");
        }
    }
}
