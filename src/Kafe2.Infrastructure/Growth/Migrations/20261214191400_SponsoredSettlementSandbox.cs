using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Growth.Migrations;

[DbContext(typeof(KafeGrowthDbContext))]
[Migration("20261214191400_SponsoredSettlementSandbox")]
public sealed class SponsoredSettlementSandbox : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)=>migrationBuilder.Sql("""
        CREATE TABLE v2.SponsoredSettlementSandbox(
          PurchaseId uniqueidentifier NOT NULL CONSTRAINT PK_V2_SponsoredSettlementSandbox PRIMARY KEY,
          TestReceiptId uniqueidentifier NOT NULL,
          ProofUtc datetimeoffset NOT NULL,
          RecordedUtc datetimeoffset NOT NULL,
          CustomerRial bigint NOT NULL,
          SiteSponsorRial bigint NOT NULL,
          BranchSponsorRial bigint NOT NULL,
          GrossRial bigint NOT NULL,
          CONSTRAINT FK_V2_SponsoredSettlementSnapshot FOREIGN KEY(PurchaseId) REFERENCES v2.SponsoredCheckoutSnapshots(PurchaseId),
          CONSTRAINT UQ_V2_SponsoredSettlementReceipt UNIQUE(TestReceiptId),
          CONSTRAINT CK_V2_SponsoredSettlementBalance CHECK (RecordedUtc>=ProofUtc AND GrossRial>0 AND CustomerRial>0
            AND SiteSponsorRial>=0 AND BranchSponsorRial>=0 AND CONVERT(decimal(38,0),CustomerRial)+SiteSponsorRial+BranchSponsorRial=GrossRial)
        );
        """);
    protected override void Down(MigrationBuilder migrationBuilder)=>migrationBuilder.Sql("DROP TABLE v2.SponsoredSettlementSandbox;");
}

