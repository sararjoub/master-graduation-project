using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkillsSwap.Migrations
{
    /// <inheritdoc />
    public partial class Phase08BExpertBookingFoundation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ExpertAvailabilities_ExpertApplications_ExpertApplicationId",
                table: "ExpertAvailabilities");

            migrationBuilder.DropIndex(
                name: "IX_ExpertAvailabilities_ExpertApplicationId",
                table: "ExpertAvailabilities");

            migrationBuilder.AddColumn<DateTime>(
                name: "ExpertCreditsUpgradedAtUtc",
                table: "Subscriptions",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PurchasedExpertSessionMinutes",
                table: "Subscriptions",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ExpertId",
                table: "ExpertAvailabilities",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.Sql("""
                EXEC(N'UPDATE w SET ExpertId=a.UserId
                FROM dbo.ExpertAvailabilities w
                JOIN dbo.ExpertApplications a ON a.Id=w.ExpertApplicationId;
                IF EXISTS (
                    SELECT 1 FROM dbo.ExpertAvailabilities w
                    WHERE w.ExpertId IS NULL OR w.DayOfWeek NOT BETWEEN 0 AND 6
                    OR EXISTS (
                        SELECT 1 FROM dbo.ExpertAvailabilities other
                        WHERE other.ExpertId=w.ExpertId AND other.Id<>w.Id
                        AND (other.TimeZoneId<>w.TimeZoneId OR
                            (other.DayOfWeek=w.DayOfWeek AND other.StartsAt<w.EndsAt AND w.StartsAt<other.EndsAt))
                    )
                ) THROW 51010, ''Existing expert availability needs review before conversion.'', 1;');
                """);
            migrationBuilder.AlterColumn<Guid>(
                name: "ExpertId",
                table: "ExpertAvailabilities",
                type: "uniqueidentifier",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier",
                oldNullable: true);
            migrationBuilder.DropColumn(name: "ExpertApplicationId", table: "ExpertAvailabilities");

            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                table: "ExpertAvailabilities",
                type: "rowversion",
                rowVersion: true,
                nullable: false,
                defaultValue: new byte[0]);

            migrationBuilder.CreateTable(
                name: "ExpertAttendanceIndicators",
                columns: table => new
                {
                    ExpertBookingId = table.Column<long>(type: "bigint", nullable: false),
                    ParticipantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    Source = table.Column<int>(type: "int", nullable: false),
                    ReceivedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExpertAttendanceIndicators", x => new { x.ExpertBookingId, x.ParticipantId, x.Kind, x.Source });
                    table.CheckConstraint("CK_ExpertAttendanceIndicator_Kind", "([Source] = 0 AND [Kind] = 0) OR ([Source] = 1 AND [Kind] IN (1,2)) OR ([Source] = 2 AND [Kind] BETWEEN 0 AND 2)");
                    table.ForeignKey(
                        name: "FK_ExpertAttendanceIndicators_AspNetUsers_ParticipantId",
                        column: x => x.ParticipantId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ExpertBookings",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    LearningSessionId = table.Column<long>(type: "bigint", nullable: false),
                    ApprovalEventId = table.Column<long>(type: "bigint", nullable: false),
                    LearnerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ConfirmationKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ConfirmedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    PolicyVersion = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    SubscriptionId = table.Column<int>(type: "int", nullable: false),
                    AllocationStartsAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExpertBookings", x => x.Id);
                    table.CheckConstraint("CK_ExpertBooking_Policy", "LEN(LTRIM(RTRIM([PolicyVersion]))) > 0 AND [ConfirmationKey] <> '00000000-0000-0000-0000-000000000000'");
                    table.ForeignKey(
                        name: "FK_ExpertBookings_AspNetUsers_LearnerId",
                        column: x => x.LearnerId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExpertBookings_ExpertApplicationEvents_ApprovalEventId",
                        column: x => x.ApprovalEventId,
                        principalTable: "ExpertApplicationEvents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExpertBookings_ExpertCreditAllocation_SubscriptionId_AllocationStartsAtUtc",
                        columns: x => new { x.SubscriptionId, x.AllocationStartsAtUtc },
                        principalTable: "ExpertCreditAllocation",
                        principalColumns: new[] { "SubscriptionId", "StartsAtUtc" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExpertBookings_LearningSessions_LearningSessionId",
                        column: x => x.LearningSessionId,
                        principalTable: "LearningSessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ExpertCreditMovements",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ExpertBookingId = table.Column<long>(type: "bigint", nullable: true),
                    SubscriptionId = table.Column<int>(type: "int", nullable: false),
                    AllocationStartsAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExpertCreditMovements", x => x.Id);
                    table.CheckConstraint("CK_ExpertCreditMovement_Kind", "([Kind] = 0 AND [ExpertBookingId] IS NULL AND [Quantity] > 0) OR ([Kind] IN (1,2) AND [ExpertBookingId] IS NOT NULL AND [Quantity] = 1)");
                    table.ForeignKey(
                        name: "FK_ExpertCreditMovements_ExpertBookings_ExpertBookingId",
                        column: x => x.ExpertBookingId,
                        principalTable: "ExpertBookings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExpertCreditMovements_ExpertCreditAllocation_SubscriptionId_AllocationStartsAtUtc",
                        columns: x => new { x.SubscriptionId, x.AllocationStartsAtUtc },
                        principalTable: "ExpertCreditAllocation",
                        principalColumns: new[] { "SubscriptionId", "StartsAtUtc" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ExpertDisputes",
                columns: table => new
                {
                    ExpertBookingId = table.Column<long>(type: "bigint", nullable: false),
                    LearnerSubmitterId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    OpenedByAdministratorId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SubmittedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(1500)", maxLength: 1500, nullable: false),
                    Decision = table.Column<int>(type: "int", nullable: false),
                    DecisionReason = table.Column<string>(type: "nvarchar(1500)", maxLength: 1500, nullable: true),
                    ReviewedByAdministratorId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DecidedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExpertDisputes", x => x.ExpertBookingId);
                    table.CheckConstraint("CK_ExpertDispute_Decision", "LEN(LTRIM(RTRIM([Reason]))) > 0 AND (([LearnerSubmitterId] IS NULL AND [OpenedByAdministratorId] IS NOT NULL) OR ([LearnerSubmitterId] IS NOT NULL AND [OpenedByAdministratorId] IS NULL)) AND (([Decision] = 0 AND [DecidedAtUtc] IS NULL AND [ReviewedByAdministratorId] IS NULL AND [DecisionReason] IS NULL) OR ([Decision] BETWEEN 1 AND 3 AND [DecidedAtUtc] IS NOT NULL AND [DecidedAtUtc] >= [SubmittedAtUtc] AND [ReviewedByAdministratorId] IS NOT NULL AND [DecisionReason] IS NOT NULL AND LEN(LTRIM(RTRIM([DecisionReason]))) > 0))");
                    table.ForeignKey(
                        name: "FK_ExpertDisputes_AspNetUsers_LearnerSubmitterId",
                        column: x => x.LearnerSubmitterId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExpertDisputes_AspNetUsers_OpenedByAdministratorId",
                        column: x => x.OpenedByAdministratorId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExpertDisputes_AspNetUsers_ReviewedByAdministratorId",
                        column: x => x.ReviewedByAdministratorId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExpertDisputes_ExpertBookings_ExpertBookingId",
                        column: x => x.ExpertBookingId,
                        principalTable: "ExpertBookings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ExpertEarnings",
                columns: table => new
                {
                    ExpertBookingId = table.Column<long>(type: "bigint", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(10,2)", precision: 10, scale: 2, nullable: false),
                    Currency = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    SettledAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExpertEarnings", x => x.ExpertBookingId);
                    table.CheckConstraint("CK_ExpertEarning_Settlement", "[Amount] > 0 AND [Currency] = 'USD' AND (([State] = 0 AND [SettledAtUtc] IS NULL) OR ([State] IN (1,2) AND [SettledAtUtc] IS NOT NULL AND [SettledAtUtc] >= [CreatedAtUtc]))");
                    table.ForeignKey(
                        name: "FK_ExpertEarnings_ExpertBookings_ExpertBookingId",
                        column: x => x.ExpertBookingId,
                        principalTable: "ExpertBookings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.UpdateData(
                table: "Plans",
                keyColumn: "Id",
                keyValue: 2,
                columns: new[] { "ExpertSessionMinutes", "MonthlyExpertCredits" },
                values: new object[] { 40, 4 });

            migrationBuilder.CreateIndex(
                name: "IX_ExpertAvailabilities_ExpertId_DayOfWeek_StartsAt",
                table: "ExpertAvailabilities",
                columns: new[] { "ExpertId", "DayOfWeek", "StartsAt" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_ExpertAvailability_Day",
                table: "ExpertAvailabilities",
                sql: "[DayOfWeek] BETWEEN 0 AND 6");

            migrationBuilder.CreateIndex(
                name: "IX_ExpertAttendanceIndicators_ParticipantId",
                table: "ExpertAttendanceIndicators",
                column: "ParticipantId");

            migrationBuilder.CreateIndex(
                name: "IX_ExpertBookings_ApprovalEventId",
                table: "ExpertBookings",
                column: "ApprovalEventId");

            migrationBuilder.CreateIndex(
                name: "IX_ExpertBookings_LearnerId_ConfirmationKey",
                table: "ExpertBookings",
                columns: new[] { "LearnerId", "ConfirmationKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExpertBookings_LearningSessionId",
                table: "ExpertBookings",
                column: "LearningSessionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExpertBookings_SubscriptionId_AllocationStartsAtUtc",
                table: "ExpertBookings",
                columns: new[] { "SubscriptionId", "AllocationStartsAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ExpertCreditMovements_ExpertBookingId_Kind",
                table: "ExpertCreditMovements",
                columns: new[] { "ExpertBookingId", "Kind" },
                unique: true,
                filter: "[ExpertBookingId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ExpertCreditMovements_SubscriptionId_AllocationStartsAtUtc",
                table: "ExpertCreditMovements",
                columns: new[] { "SubscriptionId", "AllocationStartsAtUtc" },
                unique: true,
                filter: "[Kind] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_ExpertDisputes_LearnerSubmitterId",
                table: "ExpertDisputes",
                column: "LearnerSubmitterId");

            migrationBuilder.CreateIndex(
                name: "IX_ExpertDisputes_OpenedByAdministratorId",
                table: "ExpertDisputes",
                column: "OpenedByAdministratorId");

            migrationBuilder.CreateIndex(
                name: "IX_ExpertDisputes_ReviewedByAdministratorId",
                table: "ExpertDisputes",
                column: "ReviewedByAdministratorId");

            migrationBuilder.AddForeignKey(
                name: "FK_ExpertAvailabilities_AspNetUsers_ExpertId",
                table: "ExpertAvailabilities",
                column: "ExpertId",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_ExpertAttendanceIndicators_ExpertBookings_ExpertBookingId",
                table: "ExpertAttendanceIndicators",
                column: "ExpertBookingId",
                principalTable: "ExpertBookings",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql("""
                EXEC(N'CREATE TRIGGER dbo.TR_ExpertBookings_Consistency ON dbo.ExpertBookings AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (SELECT 1 FROM inserted i
                        JOIN dbo.LearningSessions s ON s.Id=i.LearningSessionId
                        JOIN dbo.LearningRequests r ON r.Id=s.LearningRequestId
                        JOIN dbo.ExpertApplicationEvents e ON e.Id=i.ApprovalEventId
                        JOIN dbo.ExpertApplications a ON a.Id=e.ExpertApplicationId
                        LEFT JOIN dbo.ExpertApplicationRevisions revision ON revision.Id=e.RevisionId
                        JOIN dbo.Subscriptions sub ON sub.Id=i.SubscriptionId
                        JOIN dbo.ExpertCreditAllocation c ON c.SubscriptionId=i.SubscriptionId AND c.StartsAtUtc=i.AllocationStartsAtUtc
                        WHERE r.IsExpertBooking=0 OR r.Status<>1 OR r.LearnerId<>i.LearnerId OR sub.UserId<>i.LearnerId
                           OR r.TeacherId<>a.UserId OR r.SkillId<>a.SkillId OR a.Status<>2 OR e.Type<>3 OR e.NewStatus<>2
                           OR revision.Id IS NULL OR a.CurrentRevisionNumber IS NULL OR a.CurrentRevisionNumber<>revision.RevisionNumber
                           OR i.ConfirmedAtUtc<c.StartsAtUtc OR i.ConfirmedAtUtc>=c.EndsAtUtc OR s.StartsAt<c.StartsAtUtc
                           OR DATEADD(minute,s.DurationMinutes,s.StartsAt)>c.EndsAtUtc
                    ) THROW 51012, ''Inconsistent expert booking association.'', 1;
                END');
                """);

            migrationBuilder.Sql("""
                EXEC(N'CREATE TRIGGER dbo.TR_ExpertAttendanceIndicators_Consistency ON dbo.ExpertAttendanceIndicators AFTER INSERT, UPDATE AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (SELECT 1 FROM inserted i JOIN dbo.ExpertBookings b ON b.Id=i.ExpertBookingId
                      JOIN dbo.LearningSessions s ON s.Id=b.LearningSessionId JOIN dbo.LearningRequests r ON r.Id=s.LearningRequestId
                      WHERE i.ParticipantId NOT IN (r.LearnerId,r.TeacherId))
                        THROW 51013, ''The attendance indicator must belong to a participant.'', 1;
                END');
                """);

            migrationBuilder.Sql("""
                EXEC(N'CREATE TRIGGER dbo.TR_ExpertDisputes_Consistency ON dbo.ExpertDisputes AFTER INSERT, UPDATE AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (SELECT 1 FROM inserted i JOIN dbo.ExpertBookings b ON b.Id=i.ExpertBookingId
                       JOIN dbo.LearningSessions s ON s.Id=b.LearningSessionId
                       WHERE i.LearnerSubmitterId IS NOT NULL AND (i.LearnerSubmitterId<>b.LearnerId OR
                           i.SubmittedAtUtc<DATEADD(minute,s.DurationMinutes,s.StartsAt) OR
                           i.SubmittedAtUtc>=DATEADD(hour,24,DATEADD(minute,s.DurationMinutes,s.StartsAt))))
                        THROW 51014, ''Dispute submitter or window is invalid.'', 1;
                    IF EXISTS (SELECT 1 FROM deleted WHERE Decision<>0)
                        THROW 51015, ''Expert dispute decisions cannot be rewritten.'', 1;
                END');
                """);

            migrationBuilder.Sql("""
                EXEC(N'CREATE TRIGGER dbo.TR_ExpertAvailabilities_Consistency ON dbo.ExpertAvailabilities AFTER INSERT, UPDATE AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (SELECT 1 FROM inserted i JOIN dbo.ExpertAvailabilities w WITH (UPDLOCK,HOLDLOCK)
                      ON i.ExpertId=w.ExpertId AND i.Id<>w.Id
                      WHERE i.TimeZoneId<>w.TimeZoneId OR (i.DayOfWeek=w.DayOfWeek AND i.StartsAt<w.EndsAt AND w.StartsAt<i.EndsAt))
                        THROW 51016, ''Conflicting expert availability.'', 1;
                END');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM dbo.ExpertBookings)
                    OR EXISTS (SELECT 1 FROM dbo.ExpertCreditMovements)
                    OR EXISTS (SELECT 1 FROM dbo.ExpertAvailabilities)
                    OR EXISTS (SELECT 1 FROM dbo.Subscriptions WHERE ExpertCreditsUpgradedAtUtc IS NOT NULL OR PurchasedExpertSessionMinutes IS NOT NULL)
                    THROW 51011, 'Rollback would discard expert booking, availability or subscription history.', 1;
                """);
            migrationBuilder.Sql("DROP TRIGGER dbo.TR_ExpertBookings_Consistency;");
            migrationBuilder.Sql("DROP TRIGGER dbo.TR_ExpertAvailabilities_Consistency;");

            migrationBuilder.DropForeignKey(
                name: "FK_ExpertAvailabilities_AspNetUsers_ExpertId",
                table: "ExpertAvailabilities");

            migrationBuilder.DropTable(
                name: "ExpertAttendanceIndicators");

            migrationBuilder.DropTable(
                name: "ExpertCreditMovements");

            migrationBuilder.DropTable(
                name: "ExpertDisputes");

            migrationBuilder.DropTable(
                name: "ExpertEarnings");

            migrationBuilder.DropTable(
                name: "ExpertBookings");

            migrationBuilder.DropIndex(
                name: "IX_ExpertAvailabilities_ExpertId_DayOfWeek_StartsAt",
                table: "ExpertAvailabilities");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ExpertAvailability_Day",
                table: "ExpertAvailabilities");

            migrationBuilder.DropColumn(
                name: "ExpertCreditsUpgradedAtUtc",
                table: "Subscriptions");

            migrationBuilder.DropColumn(
                name: "PurchasedExpertSessionMinutes",
                table: "Subscriptions");

            migrationBuilder.DropColumn(
                name: "ExpertId",
                table: "ExpertAvailabilities");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                table: "ExpertAvailabilities");

            migrationBuilder.AddColumn<int>(
                name: "ExpertApplicationId",
                table: "ExpertAvailabilities",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.UpdateData(
                table: "Plans",
                keyColumn: "Id",
                keyValue: 2,
                columns: new[] { "ExpertSessionMinutes", "MonthlyExpertCredits" },
                values: new object[] { 30, 2 });

            migrationBuilder.CreateIndex(
                name: "IX_ExpertAvailabilities_ExpertApplicationId",
                table: "ExpertAvailabilities",
                column: "ExpertApplicationId");

            migrationBuilder.AddForeignKey(
                name: "FK_ExpertAvailabilities_ExpertApplications_ExpertApplicationId",
                table: "ExpertAvailabilities",
                column: "ExpertApplicationId",
                principalTable: "ExpertApplications",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
