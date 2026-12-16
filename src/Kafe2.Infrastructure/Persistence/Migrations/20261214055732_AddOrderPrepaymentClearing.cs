using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kafe2.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOrderPrepaymentClearing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_LedgerAccount_Scope",
                table: "LedgerAccounts");

            migrationBuilder.AddCheckConstraint(
                name: "CK_LedgerAccount_Scope",
                table: "LedgerAccounts",
                sql: "([Kind] IN (3,4) AND [CustomerId] IS NOT NULL AND [BranchId] IS NULL) OR ([Kind] = 5 AND [BranchId] IS NOT NULL AND [CustomerId] IS NULL) OR ([Kind] IN (1,2,6,7,8) AND [CustomerId] IS NULL AND [BranchId] IS NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("IF EXISTS(SELECT 1 FROM dbo.LedgerAccounts WHERE Kind=8) THROW 51112,'Keep the compatible ledger schema; rollback would invalidate posted or configured prepayments.',1;");
            migrationBuilder.DropCheckConstraint(
                name: "CK_LedgerAccount_Scope",
                table: "LedgerAccounts");

            migrationBuilder.AddCheckConstraint(
                name: "CK_LedgerAccount_Scope",
                table: "LedgerAccounts",
                sql: "([Kind] IN (3,4) AND [CustomerId] IS NOT NULL AND [BranchId] IS NULL) OR ([Kind] = 5 AND [BranchId] IS NOT NULL AND [CustomerId] IS NULL) OR ([Kind] IN (1,2,6,7) AND [CustomerId] IS NULL AND [BranchId] IS NULL)");
        }
    }
}

