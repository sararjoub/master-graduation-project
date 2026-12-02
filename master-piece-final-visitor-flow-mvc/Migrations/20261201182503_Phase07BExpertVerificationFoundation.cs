using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkillsSwap.Migrations
{
    /// <inheritdoc />
    public partial class Phase07BExpertVerificationFoundation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ExpertApplications_Skills_SkillId",
                table: "ExpertApplications");

            migrationBuilder.AddColumn<int>(
                name: "CurrentRevisionNumber",
                table: "ExpertApplications",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                table: "ExpertApplications",
                type: "rowversion",
                rowVersion: true,
                nullable: false,
                defaultValue: new byte[0]);

            migrationBuilder.CreateTable(
                name: "ExpertApplicationRevisions",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ExpertApplicationId = table.Column<int>(type: "int", nullable: false),
                    RevisionNumber = table.Column<int>(type: "int", nullable: false),
                    Experience = table.Column<string>(type: "nvarchar(3000)", maxLength: 3000, nullable: false),
                    TeachingApproach = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                    PortfolioUrl = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    SampleUrl = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    SubmittedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SubmittedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExpertApplicationRevisions", x => x.Id);
                    table.UniqueConstraint("AK_ExpertApplicationRevisions_ExpertApplicationId_Id", x => new { x.ExpertApplicationId, x.Id });
                    table.UniqueConstraint("AK_ExpertApplicationRevisions_ExpertApplicationId_RevisionNumber", x => new { x.ExpertApplicationId, x.RevisionNumber });
                    table.CheckConstraint("CK_ExpertRevision_Number", "[RevisionNumber] > 0");
                    table.ForeignKey(
                        name: "FK_ExpertApplicationRevisions_AspNetUsers_SubmittedByUserId",
                        column: x => x.SubmittedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExpertApplicationRevisions_ExpertApplications_ExpertApplicationId",
                        column: x => x.ExpertApplicationId,
                        principalTable: "ExpertApplications",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ExpertApplicationDocuments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RevisionId = table.Column<long>(type: "bigint", nullable: false),
                    Type = table.Column<int>(type: "int", nullable: false),
                    StorageKey = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    DisplayFileName = table.Column<string>(type: "nvarchar(180)", maxLength: 180, nullable: false),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    ContentType = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                    RetainUntilUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DeletedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExpertApplicationDocuments", x => x.Id);
                    table.CheckConstraint("CK_ExpertDocument_Metadata", "[SizeBytes] BETWEEN 1 AND 5242880 AND [Type] IN (0, 1) AND [Status] IN (0, 1, 2, 3) AND [ContentType] = 'application/pdf'");
                    table.ForeignKey(
                        name: "FK_ExpertApplicationDocuments_ExpertApplicationRevisions_RevisionId",
                        column: x => x.RevisionId,
                        principalTable: "ExpertApplicationRevisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ExpertApplicationEvents",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ExpertApplicationId = table.Column<int>(type: "int", nullable: false),
                    RevisionId = table.Column<long>(type: "bigint", nullable: true),
                    Type = table.Column<int>(type: "int", nullable: false),
                    PreviousStatus = table.Column<int>(type: "int", nullable: true),
                    NewStatus = table.Column<int>(type: "int", nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(1500)", maxLength: 1500, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExpertApplicationEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExpertApplicationEvents_AspNetUsers_ActorUserId",
                        column: x => x.ActorUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExpertApplicationEvents_ExpertApplicationRevisions_ExpertApplicationId_RevisionId",
                        columns: x => new { x.ExpertApplicationId, x.RevisionId },
                        principalTable: "ExpertApplicationRevisions",
                        principalColumns: new[] { "ExpertApplicationId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExpertApplicationEvents_ExpertApplications_ExpertApplicationId",
                        column: x => x.ExpertApplicationId,
                        principalTable: "ExpertApplications",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ExpertApplications_Id_CurrentRevisionNumber",
                table: "ExpertApplications",
                columns: new[] { "Id", "CurrentRevisionNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_ExpertApplicationDocuments_RevisionId",
                table: "ExpertApplicationDocuments",
                column: "RevisionId",
                unique: true,
                filter: "[Type] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_ExpertApplicationDocuments_StorageKey",
                table: "ExpertApplicationDocuments",
                column: "StorageKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExpertApplicationEvents_ActorUserId",
                table: "ExpertApplicationEvents",
                column: "ActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_ExpertApplicationEvents_ExpertApplicationId_RevisionId",
                table: "ExpertApplicationEvents",
                columns: new[] { "ExpertApplicationId", "RevisionId" });

            migrationBuilder.CreateIndex(
                name: "IX_ExpertApplicationRevisions_SubmittedByUserId",
                table: "ExpertApplicationRevisions",
                column: "SubmittedByUserId");

            migrationBuilder.AddForeignKey(
                name: "FK_ExpertApplications_ExpertApplicationRevisions_Id_CurrentRevisionNumber",
                table: "ExpertApplications",
                columns: new[] { "Id", "CurrentRevisionNumber" },
                principalTable: "ExpertApplicationRevisions",
                principalColumns: new[] { "ExpertApplicationId", "RevisionNumber" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_ExpertApplications_Skills_SkillId",
                table: "ExpertApplications",
                column: "SkillId",
                principalTable: "Skills",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM dbo.ExpertApplicationRevisions)
                   OR EXISTS (SELECT 1 FROM dbo.ExpertApplicationEvents)
                   OR EXISTS (SELECT 1 FROM dbo.ExpertApplications WHERE Status = 5)
                    THROW 51007, 'Expert verification history exists. Preserve it before rolling back Phase 07B.', 1;
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_ExpertApplications_ExpertApplicationRevisions_Id_CurrentRevisionNumber",
                table: "ExpertApplications");

            migrationBuilder.DropForeignKey(
                name: "FK_ExpertApplications_Skills_SkillId",
                table: "ExpertApplications");

            migrationBuilder.DropTable(
                name: "ExpertApplicationDocuments");

            migrationBuilder.DropTable(
                name: "ExpertApplicationEvents");

            migrationBuilder.DropTable(
                name: "ExpertApplicationRevisions");

            migrationBuilder.DropIndex(
                name: "IX_ExpertApplications_Id_CurrentRevisionNumber",
                table: "ExpertApplications");

            migrationBuilder.DropColumn(
                name: "CurrentRevisionNumber",
                table: "ExpertApplications");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                table: "ExpertApplications");

            migrationBuilder.AddForeignKey(
                name: "FK_ExpertApplications_Skills_SkillId",
                table: "ExpertApplications",
                column: "SkillId",
                principalTable: "Skills",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
