using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkillsSwap.Migrations
{
    /// <inheritdoc />
    public partial class ContactMessages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ContactMessages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    FullName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Email = table.Column<string>(type: "nvarchar(254)", maxLength: 254, nullable: false),
                    IsMemberSubmission = table.Column<bool>(type: "bit", nullable: false),
                    Category = table.Column<int>(type: "int", nullable: false),
                    Subject = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    Message = table.Column<string>(type: "nvarchar(3000)", maxLength: 3000, nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ReadAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ResolvedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    InternalAdminNotes = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ContactMessages", x => x.Id);
                    table.CheckConstraint("CK_ContactMessages_Category", "[Category] BETWEEN 1 AND 7");
                    table.CheckConstraint("CK_ContactMessages_Member", "[UserId] IS NULL OR [IsMemberSubmission] = 1");
                    table.CheckConstraint("CK_ContactMessages_Read", "([Status] = 0 AND [ReadAtUtc] IS NULL) OR ([Status] <> 0 AND [ReadAtUtc] IS NOT NULL)");
                    table.CheckConstraint("CK_ContactMessages_RequiredText", "LEN(LTRIM(RTRIM([FullName]))) > 0 AND LEN(LTRIM(RTRIM([Email]))) > 0 AND LEN(LTRIM(RTRIM([Subject]))) > 0 AND LEN(LTRIM(RTRIM([Message]))) > 0");
                    table.CheckConstraint("CK_ContactMessages_Resolution", "([Status] = 2 AND [ResolvedAtUtc] IS NOT NULL) OR [Status] = 4 OR ([Status] IN (0, 1, 3) AND [ResolvedAtUtc] IS NULL)");
                    table.CheckConstraint("CK_ContactMessages_Status", "[Status] BETWEEN 0 AND 4");
                    table.ForeignKey(
                        name: "FK_ContactMessages_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ContactMessages_CreatedAtUtc_Id",
                table: "ContactMessages",
                columns: new[] { "CreatedAtUtc", "Id" },
                descending: new bool[0]);

            migrationBuilder.CreateIndex(
                name: "IX_ContactMessages_Status",
                table: "ContactMessages",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_ContactMessages_UserId",
                table: "ContactMessages",
                column: "UserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("IF EXISTS (SELECT 1 FROM dbo.ContactMessages) THROW 51040, 'Contact messages exist. Rollback is blocked.', 1;");
            migrationBuilder.DropTable(
                name: "ContactMessages");
        }
    }
}
