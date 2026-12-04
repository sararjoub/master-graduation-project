using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkillsSwap.Migrations
{
    /// <inheritdoc />
    public partial class Phase10DLearningPathAcceptance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "Goal",
                table: "CareerPaths",
                type: "nvarchar(240)",
                maxLength: 240,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(200)",
                oldMaxLength: 200);

            migrationBuilder.AddColumn<DateTime>(
                name: "ArchivedAtUtc",
                table: "CareerPaths",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CataloguePreferencesJson",
                table: "CareerPaths",
                type: "nvarchar(512)",
                maxLength: 512,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SourcePreviewId",
                table: "CareerPaths",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Title",
                table: "CareerPaths",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_CareerPaths_OneActivePerUser",
                table: "CareerPaths",
                column: "UserId",
                unique: true,
                filter: "[Status] = 4");

            // Compile this filtered index after SQL Server has added SourcePreviewId in the deployment batch.
            migrationBuilder.Sql("""
                EXEC(N'CREATE UNIQUE INDEX [IX_CareerPaths_SourcePreviewId]
                    ON [dbo].[CareerPaths] ([SourcePreviewId]) WHERE [SourcePreviewId] IS NOT NULL');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (
                    SELECT 1 FROM dbo.CareerPaths WHERE SourcePreviewId IS NOT NULL OR Title IS NOT NULL
                        OR CataloguePreferencesJson IS NOT NULL OR ArchivedAtUtc IS NOT NULL OR DATALENGTH(Goal) > 400
                )
                    THROW 51001, 'Rollback would discard saved academic path information.', 1;
                """);

            migrationBuilder.DropIndex(
                name: "IX_CareerPaths_OneActivePerUser",
                table: "CareerPaths");

            migrationBuilder.DropIndex(
                name: "IX_CareerPaths_SourcePreviewId",
                table: "CareerPaths");

            migrationBuilder.DropColumn(
                name: "ArchivedAtUtc",
                table: "CareerPaths");

            migrationBuilder.DropColumn(
                name: "CataloguePreferencesJson",
                table: "CareerPaths");

            migrationBuilder.DropColumn(
                name: "SourcePreviewId",
                table: "CareerPaths");

            migrationBuilder.DropColumn(
                name: "Title",
                table: "CareerPaths");

            migrationBuilder.AlterColumn<string>(
                name: "Goal",
                table: "CareerPaths",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(240)",
                oldMaxLength: 240);
        }
    }
}
