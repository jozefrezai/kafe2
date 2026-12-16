using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kafe2.Infrastructure.Growth.Migrations
{
    /// <inheritdoc />
    public partial class RewardCreditsAndPolicies : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RewardPrograms",
                schema: "v2",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Code = table.Column<string>(type: "varchar(56)", unicode: false, maxLength: 56, nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Enabled = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RewardPrograms", x => x.Id);
                    table.CheckConstraint("CK_V2_RewardProgram_Scope", "([Kind]=2 AND [BranchId] IS NOT NULL) OR ([Kind] IN(1,3,4,5) AND [BranchId] IS NULL)");
                });

            migrationBuilder.CreateTable(
                name: "RewardPolicyVersions",
                schema: "v2",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProgramId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Revision = table.Column<int>(type: "int", nullable: false),
                    FundingSource = table.Column<int>(type: "int", nullable: false),
                    FixedAwardRial = table.Column<long>(type: "bigint", nullable: true),
                    AwardBasisPoints = table.Column<int>(type: "int", nullable: true),
                    MinimumOrderRial = table.Column<long>(type: "bigint", nullable: false),
                    MaximumAwardRial = table.Column<long>(type: "bigint", nullable: true),
                    GiftLifetimeDays = table.Column<int>(type: "int", nullable: true),
                    EffectiveFromUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    EffectiveUntilUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RewardPolicyVersions", x => x.Id);
                    table.UniqueConstraint("AK_RewardPolicyVersions_Id_ProgramId", x => new { x.Id, x.ProgramId });
                    table.CheckConstraint("CK_V2_RewardPolicy_Dates", "[EffectiveUntilUtc] IS NULL OR [EffectiveUntilUtc]>[EffectiveFromUtc]");
                    table.CheckConstraint("CK_V2_RewardPolicy_Limits", "[Revision]>0 AND [MinimumOrderRial]>=0 AND [FundingSource] IN(1,2) AND ([MaximumAwardRial] IS NULL OR [MaximumAwardRial]>0) AND ([GiftLifetimeDays] IS NULL OR [GiftLifetimeDays] BETWEEN 1 AND 3650)");
                    table.CheckConstraint("CK_V2_RewardPolicy_Mode", "([FixedAwardRial] IS NOT NULL AND [FixedAwardRial]>0 AND [AwardBasisPoints] IS NULL) OR ([FixedAwardRial] IS NULL AND [AwardBasisPoints] BETWEEN 1 AND 10000)");
                    table.ForeignKey(
                        name: "FK_RewardPolicyVersions_RewardPrograms_ProgramId",
                        column: x => x.ProgramId,
                        principalSchema: "v2",
                        principalTable: "RewardPrograms",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "GiftCredits",
                schema: "v2",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProgramId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PolicyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BeneficiaryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PurchaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    EventKey = table.Column<string>(type: "varchar(130)", unicode: false, maxLength: 130, nullable: false),
                    FundingSource = table.Column<int>(type: "int", nullable: false),
                    IssuedRial = table.Column<long>(type: "bigint", nullable: false),
                    AvailableRial = table.Column<long>(type: "bigint", nullable: false),
                    IssuedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ExpiresUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GiftCredits", x => x.Id);
                    table.CheckConstraint("CK_V2_Gift_Balance", "[IssuedRial]>0 AND [AvailableRial]>=0 AND [AvailableRial]<=[IssuedRial] AND [FundingSource] IN(1,2)");
                    table.CheckConstraint("CK_V2_Gift_Dates", "[ExpiresUtc] IS NULL OR [ExpiresUtc]>[IssuedUtc]");
                    table.ForeignKey(
                        name: "FK_GiftCredits_RewardPolicyVersions_PolicyId_ProgramId",
                        columns: x => new { x.PolicyId, x.ProgramId },
                        principalSchema: "v2",
                        principalTable: "RewardPolicyVersions",
                        principalColumns: new[] { "Id", "ProgramId" });
                });

            migrationBuilder.CreateTable(
                name: "RewardPointMovements",
                schema: "v2",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProgramId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PolicyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BeneficiaryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PurchaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CorrectsId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    EventKey = table.Column<string>(type: "varchar(130)", unicode: false, maxLength: 130, nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    Points = table.Column<long>(type: "bigint", nullable: false),
                    RecordedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RewardPointMovements", x => x.Id);
                    table.CheckConstraint("CK_V2_Points_Sign", "([Kind]=1 AND [Points]>0 AND [CorrectsId] IS NULL) OR ([Kind] IN(2,4) AND [Points]<0 AND [CorrectsId] IS NULL) OR ([Kind]=3 AND [Points]<>0 AND [CorrectsId] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_RewardPointMovements_RewardPointMovements_CorrectsId",
                        column: x => x.CorrectsId,
                        principalSchema: "v2",
                        principalTable: "RewardPointMovements",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_RewardPointMovements_RewardPolicyVersions_PolicyId_ProgramId",
                        columns: x => new { x.PolicyId, x.ProgramId },
                        principalSchema: "v2",
                        principalTable: "RewardPolicyVersions",
                        principalColumns: new[] { "Id", "ProgramId" });
                });

            migrationBuilder.CreateTable(
                name: "GiftCreditMovements",
                schema: "v2",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreditId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PurchaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ReversesId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    EventKey = table.Column<string>(type: "varchar(130)", unicode: false, maxLength: 130, nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    AmountRial = table.Column<long>(type: "bigint", nullable: false),
                    RecordedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GiftCreditMovements", x => x.Id);
                    table.UniqueConstraint("AK_GiftCreditMovements_Id_CreditId", x => new { x.Id, x.CreditId });
                    table.CheckConstraint("CK_V2_GiftMovement_Source", "[AmountRial]>0 AND (([Kind]=1 AND [PurchaseId] IS NOT NULL AND [ReversesId] IS NULL) OR ([Kind]=2 AND [PurchaseId] IS NULL AND [ReversesId] IS NULL) OR ([Kind]=3 AND [ReversesId] IS NOT NULL))");
                    table.ForeignKey(
                        name: "FK_GiftCreditMovements_GiftCreditMovements_ReversesId_CreditId",
                        columns: x => new { x.ReversesId, x.CreditId },
                        principalSchema: "v2",
                        principalTable: "GiftCreditMovements",
                        principalColumns: new[] { "Id", "CreditId" });
                    table.ForeignKey(
                        name: "FK_GiftCreditMovements_GiftCredits_CreditId",
                        column: x => x.CreditId,
                        principalSchema: "v2",
                        principalTable: "GiftCredits",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_GiftCreditMovements_CreditId_EventKey",
                schema: "v2",
                table: "GiftCreditMovements",
                columns: new[] { "CreditId", "EventKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GiftCreditMovements_ReversesId",
                schema: "v2",
                table: "GiftCreditMovements",
                column: "ReversesId",
                unique: true,
                filter: "[ReversesId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_GiftCreditMovements_ReversesId_CreditId",
                schema: "v2",
                table: "GiftCreditMovements",
                columns: new[] { "ReversesId", "CreditId" });

            migrationBuilder.CreateIndex(
                name: "IX_GiftCredits_BeneficiaryId_ExpiresUtc",
                schema: "v2",
                table: "GiftCredits",
                columns: new[] { "BeneficiaryId", "ExpiresUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_GiftCredits_PolicyId_ProgramId",
                schema: "v2",
                table: "GiftCredits",
                columns: new[] { "PolicyId", "ProgramId" });

            migrationBuilder.CreateIndex(
                name: "IX_GiftCredits_ProgramId_EventKey_BeneficiaryId",
                schema: "v2",
                table: "GiftCredits",
                columns: new[] { "ProgramId", "EventKey", "BeneficiaryId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RewardPointMovements_CorrectsId",
                schema: "v2",
                table: "RewardPointMovements",
                column: "CorrectsId");

            migrationBuilder.CreateIndex(
                name: "IX_RewardPointMovements_PolicyId_ProgramId",
                schema: "v2",
                table: "RewardPointMovements",
                columns: new[] { "PolicyId", "ProgramId" });

            migrationBuilder.CreateIndex(
                name: "IX_RewardPointMovements_ProgramId_BeneficiaryId_RecordedUtc",
                schema: "v2",
                table: "RewardPointMovements",
                columns: new[] { "ProgramId", "BeneficiaryId", "RecordedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_RewardPointMovements_ProgramId_EventKey_BeneficiaryId",
                schema: "v2",
                table: "RewardPointMovements",
                columns: new[] { "ProgramId", "EventKey", "BeneficiaryId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RewardPolicyVersions_ProgramId_Revision",
                schema: "v2",
                table: "RewardPolicyVersions",
                columns: new[] { "ProgramId", "Revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_V2_RewardPolicy_Open",
                schema: "v2",
                table: "RewardPolicyVersions",
                column: "ProgramId",
                unique: true,
                filter: "[EffectiveUntilUtc] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_RewardPrograms_Code",
                schema: "v2",
                table: "RewardPrograms",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RewardPrograms_Kind_BranchId",
                schema: "v2",
                table: "RewardPrograms",
                columns: new[] { "Kind", "BranchId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "GiftCreditMovements",
                schema: "v2");

            migrationBuilder.DropTable(
                name: "RewardPointMovements",
                schema: "v2");

            migrationBuilder.DropTable(
                name: "GiftCredits",
                schema: "v2");

            migrationBuilder.DropTable(
                name: "RewardPolicyVersions",
                schema: "v2");

            migrationBuilder.DropTable(
                name: "RewardPrograms",
                schema: "v2");
        }
    }
}
