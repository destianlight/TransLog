using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TransLog.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class Part9b1 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AiAttempts",
                table: "NoteAttachments",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "AiCachedTokens",
                table: "NoteAttachments",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AiCategoryId",
                table: "NoteAttachments",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "AiCostUsd",
                table: "NoteAttachments",
                type: "decimal(12,6)",
                precision: 12,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "AiCostZar",
                table: "NoteAttachments",
                type: "decimal(12,4)",
                precision: 12,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AiInputTokens",
                table: "NoteAttachments",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AiInsight",
                table: "NoteAttachments",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "AiLockedUntil",
                table: "NoteAttachments",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AiMilliseconds",
                table: "NoteAttachments",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AiModel",
                table: "NoteAttachments",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "AiNextTryAt",
                table: "NoteAttachments",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AiOutputTokens",
                table: "NoteAttachments",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "AiPeak",
                table: "NoteAttachments",
                type: "bit",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AiPriceId",
                table: "NoteAttachments",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AiPromptVersion",
                table: "NoteAttachments",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AiProviderId",
                table: "NoteAttachments",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AiRawJson",
                table: "NoteAttachments",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "AiReadAt",
                table: "NoteAttachments",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AiReason",
                table: "NoteAttachments",
                type: "nvarchar(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AiResult",
                table: "NoteAttachments",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AiStepId",
                table: "NoteAttachments",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AiStepName",
                table: "NoteAttachments",
                type: "nvarchar(140)",
                maxLength: 140,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "AiUsdToZar",
                table: "NoteAttachments",
                type: "decimal(10,4)",
                precision: 10,
                scale: 4,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_NoteAttachments_AiReadAt",
                table: "NoteAttachments",
                column: "AiReadAt");

            migrationBuilder.CreateIndex(
                name: "IX_NoteAttachments_AiResult_AiNextTryAt",
                table: "NoteAttachments",
                columns: new[] { "AiResult", "AiNextTryAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_NoteAttachments_AiReadAt",
                table: "NoteAttachments");

            migrationBuilder.DropIndex(
                name: "IX_NoteAttachments_AiResult_AiNextTryAt",
                table: "NoteAttachments");

            migrationBuilder.DropColumn(
                name: "AiAttempts",
                table: "NoteAttachments");

            migrationBuilder.DropColumn(
                name: "AiCachedTokens",
                table: "NoteAttachments");

            migrationBuilder.DropColumn(
                name: "AiCategoryId",
                table: "NoteAttachments");

            migrationBuilder.DropColumn(
                name: "AiCostUsd",
                table: "NoteAttachments");

            migrationBuilder.DropColumn(
                name: "AiCostZar",
                table: "NoteAttachments");

            migrationBuilder.DropColumn(
                name: "AiInputTokens",
                table: "NoteAttachments");

            migrationBuilder.DropColumn(
                name: "AiInsight",
                table: "NoteAttachments");

            migrationBuilder.DropColumn(
                name: "AiLockedUntil",
                table: "NoteAttachments");

            migrationBuilder.DropColumn(
                name: "AiMilliseconds",
                table: "NoteAttachments");

            migrationBuilder.DropColumn(
                name: "AiModel",
                table: "NoteAttachments");

            migrationBuilder.DropColumn(
                name: "AiNextTryAt",
                table: "NoteAttachments");

            migrationBuilder.DropColumn(
                name: "AiOutputTokens",
                table: "NoteAttachments");

            migrationBuilder.DropColumn(
                name: "AiPeak",
                table: "NoteAttachments");

            migrationBuilder.DropColumn(
                name: "AiPriceId",
                table: "NoteAttachments");

            migrationBuilder.DropColumn(
                name: "AiPromptVersion",
                table: "NoteAttachments");

            migrationBuilder.DropColumn(
                name: "AiProviderId",
                table: "NoteAttachments");

            migrationBuilder.DropColumn(
                name: "AiRawJson",
                table: "NoteAttachments");

            migrationBuilder.DropColumn(
                name: "AiReadAt",
                table: "NoteAttachments");

            migrationBuilder.DropColumn(
                name: "AiReason",
                table: "NoteAttachments");

            migrationBuilder.DropColumn(
                name: "AiResult",
                table: "NoteAttachments");

            migrationBuilder.DropColumn(
                name: "AiStepId",
                table: "NoteAttachments");

            migrationBuilder.DropColumn(
                name: "AiStepName",
                table: "NoteAttachments");

            migrationBuilder.DropColumn(
                name: "AiUsdToZar",
                table: "NoteAttachments");
        }
    }
}
