using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kafe2.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddWalletHoldRelease : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_WalletHolds_WalletAccountId_ExpiresUtc",
                table: "WalletHolds");

            migrationBuilder.DropCheckConstraint(
                name: "CK_WalletHold_Amount",
                table: "WalletHolds");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ReleasedUtc",
                table: "WalletHolds",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_WalletHolds_WalletAccountId_ExpiresUtc",
                table: "WalletHolds",
                columns: new[] { "WalletAccountId", "ExpiresUtc" },
                filter: "[ResolutionDocumentId] IS NULL AND [ReleasedUtc] IS NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_WalletHold_Amount",
                table: "WalletHolds",
                sql: "[AmountRial] > 0 AND ([ResolutionDocumentId] IS NULL OR [ReleasedUtc] IS NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("IF EXISTS(SELECT 1 FROM dbo.WalletHolds WHERE ReleasedUtc IS NOT NULL) THROW 51113,'Keep the compatible wallet schema; rollback would reactivate released wallet holds.',1;");
            migrationBuilder.DropIndex(
                name: "IX_WalletHolds_WalletAccountId_ExpiresUtc",
                table: "WalletHolds");

            migrationBuilder.DropCheckConstraint(
                name: "CK_WalletHold_Amount",
                table: "WalletHolds");

            migrationBuilder.DropColumn(
                name: "ReleasedUtc",
                table: "WalletHolds");

            migrationBuilder.CreateIndex(
                name: "IX_WalletHolds_WalletAccountId_ExpiresUtc",
                table: "WalletHolds",
                columns: new[] { "WalletAccountId", "ExpiresUtc" },
                filter: "[ResolutionDocumentId] IS NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_WalletHold_Amount",
                table: "WalletHolds",
                sql: "[AmountRial] > 0");
        }
    }
}

