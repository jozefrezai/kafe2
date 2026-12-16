using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Persistence.Migrations;

[DbContext(typeof(KafeDbContext))]
[Migration("20261214082500_AddNoShowTerms")]
public sealed class AddNoShowTerms : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE dbo.NoShowTerms(
          BookingId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.Bookings(Id),
          PurchaseId uniqueidentifier NOT NULL UNIQUE REFERENCES dbo.Purchases(Id),
          DocumentId uniqueidentifier NOT NULL UNIQUE REFERENCES dbo.LedgerDocuments(Id),
          PaidRial bigint NOT NULL CHECK(PaidRial>0),
          BranchRate int NOT NULL,
          RefundRate int NOT NULL,
          CONSTRAINT CK_NoShowTerms_Rates CHECK(BranchRate BETWEEN 0 AND 10000 AND RefundRate BETWEEN 0 AND 10000
            AND BranchRate+RefundRate<=10000)
        );
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        IF EXISTS(SELECT TOP 1 1 FROM dbo.NoShowTerms)
            THROW 51125, 'Keep the no-show policy snapshot and its financial history.', 1;
        DROP TABLE dbo.NoShowTerms;
        """);
}
