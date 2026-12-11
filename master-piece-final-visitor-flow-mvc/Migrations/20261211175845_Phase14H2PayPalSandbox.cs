using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkillsSwap.Migrations
{
    /// <inheritdoc />
    public partial class Phase14H2PayPalSandbox : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PayPalCheckoutAttempts",
                columns: table => new
                {
                    PaymentId = table.Column<long>(type: "bigint", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderId = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true, collation: "Latin1_General_100_BIN2"),
                    CaptureId = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true, collation: "Latin1_General_100_BIN2"),
                    ApprovalUrl = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: true),
                    CreateRequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CaptureRequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    Evidence = table.Column<int>(type: "int", nullable: false),
                    CaptureAuthorizedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ResolvedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PayPalCheckoutAttempts", x => x.PaymentId);
                    table.CheckConstraint("CK_PayPalCheckoutAttempts_RequestIds", "[CreateRequestId] <> [CaptureRequestId]");
                    table.CheckConstraint("CK_PayPalCheckoutAttempts_State", "[State] BETWEEN 0 AND 3 AND [Evidence] BETWEEN 0 AND 4 AND (([State] = 3 AND [ResolvedAtUtc] IS NOT NULL) OR ([State] <> 3 AND [ResolvedAtUtc] IS NULL)) AND ([State] NOT IN (1, 2) OR ([OrderId] IS NOT NULL AND [CaptureAuthorizedAtUtc] IS NOT NULL)) AND ([CaptureId] IS NULL OR [CaptureAuthorizedAtUtc] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_PayPalCheckoutAttempts_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PayPalCheckoutAttempts_Payments_PaymentId",
                        column: x => x.PaymentId,
                        principalTable: "Payments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PayPalCheckoutAttempts_CaptureId",
                table: "PayPalCheckoutAttempts",
                column: "CaptureId",
                unique: true,
                filter: "[CaptureId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PayPalCheckoutAttempts_CaptureRequestId",
                table: "PayPalCheckoutAttempts",
                column: "CaptureRequestId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PayPalCheckoutAttempts_CreateRequestId",
                table: "PayPalCheckoutAttempts",
                column: "CreateRequestId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PayPalCheckoutAttempts_OrderId",
                table: "PayPalCheckoutAttempts",
                column: "OrderId",
                unique: true,
                filter: "[OrderId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PayPalCheckoutAttempts_UserId",
                table: "PayPalCheckoutAttempts",
                column: "UserId",
                unique: true,
                filter: "[ResolvedAtUtc] IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PayPalCheckoutAttempts");
        }
    }
}
