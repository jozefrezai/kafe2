using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Persistence.Migrations;

[DbContext(typeof(KafeDbContext))]
[Migration("20261214082000_AddSettlementFundingEvidence")]
public sealed class AddSettlementFundingEvidence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE dbo.SettlementFundingEvidence(
          SettlementId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.SettlementRequests(Id),
          BankProofReference nvarchar(96) NOT NULL UNIQUE,
          FundedRial bigint NOT NULL CHECK(FundedRial>0),
          FundsAvailableUtc datetimeoffset NOT NULL
        );
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        IF EXISTS(SELECT TOP 1 1 FROM dbo.SettlementFundingEvidence)
            THROW 51124, 'Keep settlement funding evidence and its financial history.', 1;
        DROP TABLE dbo.SettlementFundingEvidence;
        """);
}
