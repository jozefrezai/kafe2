using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Growth.Migrations;

[DbContext(typeof(KafeGrowthDbContext))]
[Migration("20261214192200_SponsoredCancellationSandbox")]
public sealed class SponsoredCancellationSandbox : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)=>migrationBuilder.Sql("""
        CREATE TABLE v2.SponsoredCancellationSandbox(
          PurchaseId uniqueidentifier NOT NULL CONSTRAINT PK_V2_SponsoredCancellationSandbox PRIMARY KEY,
          CustomerId uniqueidentifier NOT NULL,
          RefundedNetRial bigint NOT NULL,
          RetainedCustomerRial bigint NOT NULL,
          RestoredSiteRial bigint NOT NULL,
          RestoredBranchRial bigint NOT NULL,
          CouponReusable bit NOT NULL,
          PolicyRevision int NOT NULL,
          RecordedUtc datetimeoffset NOT NULL,
          CONSTRAINT FK_V2_CancellationProofCapture FOREIGN KEY(PurchaseId) REFERENCES v2.SponsoredSettlementSandbox(PurchaseId),
          CONSTRAINT FK_V2_CancellationProofCustomer FOREIGN KEY(CustomerId) REFERENCES dbo.AspNetUsers(Id),
          CONSTRAINT CK_V2_SponsoredCancellationInputs CHECK(RefundedNetRial>=0 AND RetainedCustomerRial>=0 AND
            RestoredSiteRial>=0 AND RestoredBranchRial>=0 AND PolicyRevision>0)
        );
        """);
    protected override void Down(MigrationBuilder migrationBuilder)=>migrationBuilder.Sql("DROP TABLE v2.SponsoredCancellationSandbox;");
}

