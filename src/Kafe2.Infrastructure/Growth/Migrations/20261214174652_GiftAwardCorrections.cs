using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kafe2.Infrastructure.Growth.Migrations
{
    /// <inheritdoc />
    public partial class GiftAwardCorrections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_V2_GiftMovement_Source",
                schema: "v2",
                table: "GiftCreditMovements");

            migrationBuilder.AddCheckConstraint(
                name: "CK_V2_GiftMovement_Source",
                schema: "v2",
                table: "GiftCreditMovements",
                sql: "[AmountRial]>0 AND (([Kind]=1 AND [PurchaseId] IS NOT NULL AND [ReversesId] IS NULL) OR ([Kind]=2 AND [PurchaseId] IS NULL AND [ReversesId] IS NULL) OR ([Kind]=3 AND [ReversesId] IS NOT NULL) OR ([Kind]=4 AND [PurchaseId] IS NOT NULL AND [ReversesId] IS NULL))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_V2_GiftMovement_Source",
                schema: "v2",
                table: "GiftCreditMovements");

            migrationBuilder.AddCheckConstraint(
                name: "CK_V2_GiftMovement_Source",
                schema: "v2",
                table: "GiftCreditMovements",
                sql: "[AmountRial]>0 AND (([Kind]=1 AND [PurchaseId] IS NOT NULL AND [ReversesId] IS NULL) OR ([Kind]=2 AND [PurchaseId] IS NULL AND [ReversesId] IS NULL) OR ([Kind]=3 AND [ReversesId] IS NOT NULL))");
        }
    }
}
