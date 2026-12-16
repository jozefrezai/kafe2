using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kafe2.Infrastructure.Growth.Migrations
{
    /// <inheritdoc />
    public partial class ReferralAndMarketerRewards : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "MarketerRewardPeriods",
                schema: "v2",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProgramId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MarketerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Revision = table.Column<int>(type: "int", nullable: false),
                    FirstSaleAwardRial = table.Column<long>(type: "bigint", nullable: false),
                    CommissionShareBasisPoints = table.Column<int>(type: "int", nullable: false),
                    EffectiveFromUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    EffectiveUntilUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketerRewardPeriods", x => x.Id);
                    table.UniqueConstraint("AK_MarketerRewardPeriods_Id_ProgramId_MarketerId", x => new { x.Id, x.ProgramId, x.MarketerId });
                    table.CheckConstraint("CK_V2_MarketerRewardPeriod_Terms", "[Revision]>0 AND [FirstSaleAwardRial]>=0 AND [CommissionShareBasisPoints] BETWEEN 0 AND 10000 AND [EffectiveUntilUtc]>[EffectiveFromUtc]");
                    table.ForeignKey(
                        name: "FK_MarketerRewardPeriods_AspNetUsers_MarketerId",
                        column: x => x.MarketerId,
                        principalSchema: "dbo",
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_MarketerRewardPeriods_Branches_BranchId",
                        column: x => x.BranchId,
                        principalSchema: "dbo",
                        principalTable: "Branches",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_MarketerRewardPeriods_RewardPrograms_ProgramId",
                        column: x => x.ProgramId,
                        principalSchema: "v2",
                        principalTable: "RewardPrograms",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "ReferralCodes",
                schema: "v2",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProgramId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReferrerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Code = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    LinkTokenDigest = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    QrTokenDigest = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    CreatedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ExpiresUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RevokedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReferralCodes", x => x.Id);
                    table.UniqueConstraint("AK_ReferralCodes_Id_ProgramId_ReferrerId", x => new { x.Id, x.ProgramId, x.ReferrerId });
                    table.CheckConstraint("CK_V2_ReferralCode_Dates", "([ExpiresUtc] IS NULL OR [ExpiresUtc]>[CreatedUtc]) AND ([RevokedUtc] IS NULL OR [RevokedUtc]>=[CreatedUtc])");
                    table.CheckConstraint("CK_V2_ReferralCode_Secrets", "LEN([Code]) BETWEEN 6 AND 32 AND LEN([LinkTokenDigest])=64 AND ([QrTokenDigest] IS NULL OR LEN([QrTokenDigest])=64)");
                    table.ForeignKey(
                        name: "FK_ReferralCodes_AspNetUsers_ReferrerId",
                        column: x => x.ReferrerId,
                        principalSchema: "dbo",
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_ReferralCodes_RewardPrograms_ProgramId",
                        column: x => x.ProgramId,
                        principalSchema: "v2",
                        principalTable: "RewardPrograms",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "MarketerRewardEvents",
                schema: "v2",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProgramId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PeriodId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BeneficiaryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PurchaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EventKey = table.Column<string>(type: "varchar(130)", unicode: false, maxLength: 130, nullable: false),
                    AwardKind = table.Column<int>(type: "int", nullable: false),
                    GrantedRial = table.Column<long>(type: "bigint", nullable: false),
                    RecordedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketerRewardEvents", x => x.Id);
                    table.CheckConstraint("CK_V2_MarketerAward_Amount", "[AwardKind] BETWEEN 1 AND 3 AND [GrantedRial]>0 AND LEN([EventKey])>0");
                    table.ForeignKey(
                        name: "FK_MarketerRewardEvents_MarketerRewardPeriods_PeriodId_ProgramId_BeneficiaryId",
                        columns: x => new { x.PeriodId, x.ProgramId, x.BeneficiaryId },
                        principalSchema: "v2",
                        principalTable: "MarketerRewardPeriods",
                        principalColumns: new[] { "Id", "ProgramId", "MarketerId" });
                    table.ForeignKey(
                        name: "FK_MarketerRewardEvents_Purchases_PurchaseId",
                        column: x => x.PurchaseId,
                        principalSchema: "dbo",
                        principalTable: "Purchases",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "ReferralAttributions",
                schema: "v2",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProgramId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CodeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReferrerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RecipientId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Channel = table.Column<int>(type: "int", nullable: false),
                    AttributedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    FirstQualifyingPurchaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    QualifiedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReferralAttributions", x => x.Id);
                    table.CheckConstraint("CK_V2_ReferralAttribution_People", "[ReferrerId]<>[RecipientId] AND [Channel] BETWEEN 1 AND 3");
                    table.CheckConstraint("CK_V2_ReferralAttribution_Qualified", "([FirstQualifyingPurchaseId] IS NULL AND [QualifiedUtc] IS NULL) OR ([FirstQualifyingPurchaseId] IS NOT NULL AND [QualifiedUtc] IS NOT NULL AND [QualifiedUtc]>=[AttributedUtc])");
                    table.ForeignKey(
                        name: "FK_ReferralAttributions_AspNetUsers_RecipientId",
                        column: x => x.RecipientId,
                        principalSchema: "dbo",
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_ReferralAttributions_Purchases_FirstQualifyingPurchaseId",
                        column: x => x.FirstQualifyingPurchaseId,
                        principalSchema: "dbo",
                        principalTable: "Purchases",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_ReferralAttributions_ReferralCodes_CodeId_ProgramId_ReferrerId",
                        columns: x => new { x.CodeId, x.ProgramId, x.ReferrerId },
                        principalSchema: "v2",
                        principalTable: "ReferralCodes",
                        principalColumns: new[] { "Id", "ProgramId", "ReferrerId" });
                });

            migrationBuilder.CreateIndex(
                name: "IX_MarketerRewardEvents_PeriodId_ProgramId_BeneficiaryId",
                schema: "v2",
                table: "MarketerRewardEvents",
                columns: new[] { "PeriodId", "ProgramId", "BeneficiaryId" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketerRewardEvents_ProgramId_EventKey_BeneficiaryId",
                schema: "v2",
                table: "MarketerRewardEvents",
                columns: new[] { "ProgramId", "EventKey", "BeneficiaryId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketerRewardEvents_PurchaseId",
                schema: "v2",
                table: "MarketerRewardEvents",
                column: "PurchaseId");

            migrationBuilder.CreateIndex(
                name: "IX_MarketerRewardPeriods_BranchId_MarketerId_EffectiveFromUtc",
                schema: "v2",
                table: "MarketerRewardPeriods",
                columns: new[] { "BranchId", "MarketerId", "EffectiveFromUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketerRewardPeriods_MarketerId",
                schema: "v2",
                table: "MarketerRewardPeriods",
                column: "MarketerId");

            migrationBuilder.CreateIndex(
                name: "IX_MarketerRewardPeriods_ProgramId_BranchId_MarketerId_Revision",
                schema: "v2",
                table: "MarketerRewardPeriods",
                columns: new[] { "ProgramId", "BranchId", "MarketerId", "Revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReferralAttributions_CodeId_ProgramId_ReferrerId",
                schema: "v2",
                table: "ReferralAttributions",
                columns: new[] { "CodeId", "ProgramId", "ReferrerId" });

            migrationBuilder.CreateIndex(
                name: "IX_ReferralAttributions_FirstQualifyingPurchaseId",
                schema: "v2",
                table: "ReferralAttributions",
                column: "FirstQualifyingPurchaseId");

            migrationBuilder.CreateIndex(
                name: "IX_ReferralAttributions_ProgramId_FirstQualifyingPurchaseId",
                schema: "v2",
                table: "ReferralAttributions",
                columns: new[] { "ProgramId", "FirstQualifyingPurchaseId" },
                unique: true,
                filter: "[FirstQualifyingPurchaseId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ReferralAttributions_ProgramId_RecipientId",
                schema: "v2",
                table: "ReferralAttributions",
                columns: new[] { "ProgramId", "RecipientId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReferralAttributions_RecipientId",
                schema: "v2",
                table: "ReferralAttributions",
                column: "RecipientId");

            migrationBuilder.CreateIndex(
                name: "IX_ReferralAttributions_ReferrerId_AttributedUtc",
                schema: "v2",
                table: "ReferralAttributions",
                columns: new[] { "ReferrerId", "AttributedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ReferralCodes_Code",
                schema: "v2",
                table: "ReferralCodes",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReferralCodes_LinkTokenDigest",
                schema: "v2",
                table: "ReferralCodes",
                column: "LinkTokenDigest",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReferralCodes_ProgramId",
                schema: "v2",
                table: "ReferralCodes",
                column: "ProgramId");

            migrationBuilder.CreateIndex(
                name: "IX_ReferralCodes_QrTokenDigest",
                schema: "v2",
                table: "ReferralCodes",
                column: "QrTokenDigest",
                unique: true,
                filter: "[QrTokenDigest] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ReferralCodes_ReferrerId",
                schema: "v2",
                table: "ReferralCodes",
                column: "ReferrerId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MarketerRewardEvents",
                schema: "v2");

            migrationBuilder.DropTable(
                name: "ReferralAttributions",
                schema: "v2");

            migrationBuilder.DropTable(
                name: "MarketerRewardPeriods",
                schema: "v2");

            migrationBuilder.DropTable(
                name: "ReferralCodes",
                schema: "v2");
        }
    }
}
