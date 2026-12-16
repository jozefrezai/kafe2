using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kafe2.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ProtectJournalHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("EXEC(N'CREATE TRIGGER dbo.TR_LedgerDocuments_AppendOnly ON dbo.LedgerDocuments AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; THROW 51040, ''Ledger documents are append-only.'', 1; END');");
            migrationBuilder.Sql("EXEC(N'CREATE TRIGGER dbo.TR_LedgerEntries_AppendOnly ON dbo.LedgerEntries AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; THROW 51041, ''Ledger entries are append-only.'', 1; END');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS dbo.TR_LedgerEntries_AppendOnly;");
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS dbo.TR_LedgerDocuments_AppendOnly;");
        }
    }
}

