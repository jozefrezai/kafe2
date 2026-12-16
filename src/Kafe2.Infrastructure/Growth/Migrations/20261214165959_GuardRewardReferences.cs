using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kafe2.Infrastructure.Growth.Migrations
{
    /// <inheritdoc />
    public partial class GuardRewardReferences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_RewardPointMovements_RewardPointMovements_CorrectsId",
                schema: "v2",
                table: "RewardPointMovements");

            migrationBuilder.DropCheckConstraint(
                name: "CK_V2_RewardPolicy_Mode",
                schema: "v2",
                table: "RewardPolicyVersions");

            migrationBuilder.DropIndex(
                name: "IX_RewardPointMovements_CorrectsId",
                schema: "v2",
                table: "RewardPointMovements");

            migrationBuilder.AddUniqueConstraint(
                name: "AK_RewardPointMovements_Id_ProgramId_BeneficiaryId",
                schema: "v2",
                table: "RewardPointMovements",
                columns: new[] { "Id", "ProgramId", "BeneficiaryId" });

            migrationBuilder.CreateIndex(
                name: "IX_RewardPrograms_BranchId",
                schema: "v2",
                table: "RewardPrograms",
                column: "BranchId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_V2_RewardPolicy_Mode",
                schema: "v2",
                table: "RewardPolicyVersions",
                sql: "([FixedAwardRial] IS NOT NULL AND [FixedAwardRial]>0 AND [AwardBasisPoints] IS NULL) OR ([FixedAwardRial] IS NULL AND [AwardBasisPoints] IS NOT NULL AND [AwardBasisPoints] BETWEEN 1 AND 10000)");

            migrationBuilder.CreateIndex(
                name: "IX_RewardPointMovements_BeneficiaryId",
                schema: "v2",
                table: "RewardPointMovements",
                column: "BeneficiaryId");

            migrationBuilder.CreateIndex(
                name: "IX_RewardPointMovements_CorrectsId_ProgramId_BeneficiaryId",
                schema: "v2",
                table: "RewardPointMovements",
                columns: new[] { "CorrectsId", "ProgramId", "BeneficiaryId" });

            migrationBuilder.CreateIndex(
                name: "IX_RewardPointMovements_PurchaseId",
                schema: "v2",
                table: "RewardPointMovements",
                column: "PurchaseId");

            migrationBuilder.CreateIndex(
                name: "IX_GiftCredits_PurchaseId",
                schema: "v2",
                table: "GiftCredits",
                column: "PurchaseId");

            migrationBuilder.CreateIndex(
                name: "IX_GiftCreditMovements_PurchaseId",
                schema: "v2",
                table: "GiftCreditMovements",
                column: "PurchaseId");

            migrationBuilder.AddForeignKey(
                name: "FK_GiftCreditMovements_Purchases_PurchaseId",
                schema: "v2",
                table: "GiftCreditMovements",
                column: "PurchaseId",
                principalSchema: "dbo",
                principalTable: "Purchases",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_GiftCredits_AspNetUsers_BeneficiaryId",
                schema: "v2",
                table: "GiftCredits",
                column: "BeneficiaryId",
                principalSchema: "dbo",
                principalTable: "AspNetUsers",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_GiftCredits_Purchases_PurchaseId",
                schema: "v2",
                table: "GiftCredits",
                column: "PurchaseId",
                principalSchema: "dbo",
                principalTable: "Purchases",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_RewardPointMovements_AspNetUsers_BeneficiaryId",
                schema: "v2",
                table: "RewardPointMovements",
                column: "BeneficiaryId",
                principalSchema: "dbo",
                principalTable: "AspNetUsers",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_RewardPointMovements_Purchases_PurchaseId",
                schema: "v2",
                table: "RewardPointMovements",
                column: "PurchaseId",
                principalSchema: "dbo",
                principalTable: "Purchases",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_RewardPointMovements_RewardPointMovements_CorrectsId_ProgramId_BeneficiaryId",
                schema: "v2",
                table: "RewardPointMovements",
                columns: new[] { "CorrectsId", "ProgramId", "BeneficiaryId" },
                principalSchema: "v2",
                principalTable: "RewardPointMovements",
                principalColumns: new[] { "Id", "ProgramId", "BeneficiaryId" });

            migrationBuilder.AddForeignKey(
                name: "FK_RewardPrograms_Branches_BranchId",
                schema: "v2",
                table: "RewardPrograms",
                column: "BranchId",
                principalSchema: "dbo",
                principalTable: "Branches",
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_GiftCreditMovements_Purchases_PurchaseId",
                schema: "v2",
                table: "GiftCreditMovements");

            migrationBuilder.DropForeignKey(
                name: "FK_GiftCredits_AspNetUsers_BeneficiaryId",
                schema: "v2",
                table: "GiftCredits");

            migrationBuilder.DropForeignKey(
                name: "FK_GiftCredits_Purchases_PurchaseId",
                schema: "v2",
                table: "GiftCredits");

            migrationBuilder.DropForeignKey(
                name: "FK_RewardPointMovements_AspNetUsers_BeneficiaryId",
                schema: "v2",
                table: "RewardPointMovements");

            migrationBuilder.DropForeignKey(
                name: "FK_RewardPointMovements_Purchases_PurchaseId",
                schema: "v2",
                table: "RewardPointMovements");

            migrationBuilder.DropForeignKey(
                name: "FK_RewardPointMovements_RewardPointMovements_CorrectsId_ProgramId_BeneficiaryId",
                schema: "v2",
                table: "RewardPointMovements");

            migrationBuilder.DropForeignKey(
                name: "FK_RewardPrograms_Branches_BranchId",
                schema: "v2",
                table: "RewardPrograms");

            migrationBuilder.DropIndex(
                name: "IX_RewardPrograms_BranchId",
                schema: "v2",
                table: "RewardPrograms");

            migrationBuilder.DropCheckConstraint(
                name: "CK_V2_RewardPolicy_Mode",
                schema: "v2",
                table: "RewardPolicyVersions");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_RewardPointMovements_Id_ProgramId_BeneficiaryId",
                schema: "v2",
                table: "RewardPointMovements");

            migrationBuilder.DropIndex(
                name: "IX_RewardPointMovements_BeneficiaryId",
                schema: "v2",
                table: "RewardPointMovements");

            migrationBuilder.DropIndex(
                name: "IX_RewardPointMovements_CorrectsId_ProgramId_BeneficiaryId",
                schema: "v2",
                table: "RewardPointMovements");

            migrationBuilder.DropIndex(
                name: "IX_RewardPointMovements_PurchaseId",
                schema: "v2",
                table: "RewardPointMovements");

            migrationBuilder.DropIndex(
                name: "IX_GiftCredits_PurchaseId",
                schema: "v2",
                table: "GiftCredits");

            migrationBuilder.DropIndex(
                name: "IX_GiftCreditMovements_PurchaseId",
                schema: "v2",
                table: "GiftCreditMovements");

            migrationBuilder.AddCheckConstraint(
                name: "CK_V2_RewardPolicy_Mode",
                schema: "v2",
                table: "RewardPolicyVersions",
                sql: "([FixedAwardRial] IS NOT NULL AND [FixedAwardRial]>0 AND [AwardBasisPoints] IS NULL) OR ([FixedAwardRial] IS NULL AND [AwardBasisPoints] BETWEEN 1 AND 10000)");

            migrationBuilder.CreateIndex(
                name: "IX_RewardPointMovements_CorrectsId",
                schema: "v2",
                table: "RewardPointMovements",
                column: "CorrectsId");

            migrationBuilder.AddForeignKey(
                name: "FK_RewardPointMovements_RewardPointMovements_CorrectsId",
                schema: "v2",
                table: "RewardPointMovements",
                column: "CorrectsId",
                principalSchema: "v2",
                principalTable: "RewardPointMovements",
                principalColumn: "Id");
        }
    }
}
