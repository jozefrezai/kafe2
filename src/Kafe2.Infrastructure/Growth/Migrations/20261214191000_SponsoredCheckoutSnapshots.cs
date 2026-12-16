using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Growth.Migrations;

[DbContext(typeof(KafeGrowthDbContext))]
[Migration("20261214191000_SponsoredCheckoutSnapshots")]
public sealed class SponsoredCheckoutSnapshots : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)=>migrationBuilder.Sql("""
        CREATE TABLE v2.SponsoredCheckoutSnapshots(
          PurchaseId uniqueidentifier NOT NULL CONSTRAINT PK_V2_SponsoredCheckoutSnapshots PRIMARY KEY,
          CustomerId uniqueidentifier NOT NULL,
          PaymentId uniqueidentifier NOT NULL,
          CouponHoldId uniqueidentifier NOT NULL,
          GrossRial bigint NOT NULL,
          WalletRial bigint NOT NULL,
          GatewayRial bigint NOT NULL,
          SiteSponsorRial bigint NOT NULL,
          BranchSponsorRial bigint NOT NULL,
          FrozenUtc datetimeoffset NOT NULL,
          ExpiresUtc datetimeoffset NOT NULL,
          CONSTRAINT FK_V2_SponsoredOrder FOREIGN KEY(PurchaseId) REFERENCES dbo.Purchases(Id),
          CONSTRAINT FK_V2_SponsoredCustomer FOREIGN KEY(CustomerId) REFERENCES dbo.AspNetUsers(Id),
          CONSTRAINT FK_V2_SponsoredPayment FOREIGN KEY(PaymentId) REFERENCES dbo.PurchasePayments(Id),
          CONSTRAINT FK_V2_SponsoredCouponHold FOREIGN KEY(CouponHoldId) REFERENCES v2.CouponReservations(Id),
          CONSTRAINT UQ_V2_SponsoredPayment UNIQUE(PaymentId),
          CONSTRAINT UQ_V2_SponsoredHold UNIQUE(CouponHoldId),
          CONSTRAINT CK_V2_SponsoredTime CHECK(ExpiresUtc>FrozenUtc),
          CONSTRAINT CK_V2_SponsoredAmounts CHECK(
            GrossRial>0 AND WalletRial>=0 AND GatewayRial>=0 AND SiteSponsorRial>=0 AND BranchSponsorRial>=0
            AND CONVERT(decimal(38,0),WalletRial)+GatewayRial>0
            AND CONVERT(decimal(38,0),SiteSponsorRial)+BranchSponsorRial>0
            AND CONVERT(decimal(38,0),WalletRial)+GatewayRial+SiteSponsorRial+BranchSponsorRial=GrossRial)
        );
        """);
    protected override void Down(MigrationBuilder migrationBuilder)=>migrationBuilder.Sql("DROP TABLE v2.SponsoredCheckoutSnapshots;");
}

