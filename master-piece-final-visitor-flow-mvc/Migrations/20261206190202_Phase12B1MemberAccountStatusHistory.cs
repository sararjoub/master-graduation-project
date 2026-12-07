using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkillsSwap.Migrations
{
    /// <inheritdoc />
    public partial class Phase12B1MemberAccountStatusHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "MemberAccountStatusHistory",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    MemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AdministratorId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PreviousStatus = table.Column<int>(type: "int", nullable: false),
                    NewStatus = table.Column<int>(type: "int", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    ChangedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MemberAccountStatusHistory", x => x.Id);
                    table.CheckConstraint("CK_MemberAccountStatusHistory_Reason", "LEN(LTRIM(RTRIM([Reason]))) BETWEEN 10 AND 1000");
                    table.CheckConstraint("CK_MemberAccountStatusHistory_StatusTransition", "[PreviousStatus] IN (0, 1, 2) AND [NewStatus] IN (0, 1, 2) AND [PreviousStatus] <> [NewStatus]");
                    table.ForeignKey(
                        name: "FK_MemberAccountStatusHistory_AspNetUsers_AdministratorId",
                        column: x => x.AdministratorId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MemberAccountStatusHistory_AspNetUsers_MemberId",
                        column: x => x.MemberId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_MemberAccountStatusHistory_AdministratorId",
                table: "MemberAccountStatusHistory",
                column: "AdministratorId");

            migrationBuilder.CreateIndex(
                name: "IX_MemberAccountStatusHistory_MemberId_ChangedAtUtc",
                table: "MemberAccountStatusHistory",
                columns: new[] { "MemberId", "ChangedAtUtc" },
                descending: new[] { false, true });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [dbo].[MemberAccountStatusHistory] WITH (TABLOCKX, HOLDLOCK))
                    THROW 51212, 'Cannot roll back member status history while audit records exist.', 1;
                """);

            migrationBuilder.DropTable(
                name: "MemberAccountStatusHistory");
        }
    }
}
