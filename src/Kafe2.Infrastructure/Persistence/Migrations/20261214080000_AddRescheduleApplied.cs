using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Persistence.Migrations;

[DbContext(typeof(KafeDbContext))]
[Migration("20261214080000_AddRescheduleApplied")]
public sealed class AddRescheduleApplied : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE dbo.RescheduleApplied(
          PurchaseId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.Purchases(Id),
          OriginalBookingId uniqueidentifier NOT NULL,
          RequestId uniqueidentifier NOT NULL,
          TargetOfferId uniqueidentifier NOT NULL REFERENCES dbo.BranchOffers(Id),
          DocumentId uniqueidentifier NOT NULL UNIQUE REFERENCES dbo.LedgerDocuments(Id),
          EffectiveWalletRial bigint NOT NULL, EffectiveGatewayRial bigint NOT NULL,
          CONSTRAINT FK_RescheduleApplied_Quote FOREIGN KEY(OriginalBookingId,RequestId)
              REFERENCES dbo.RescheduleFinancialQuotes(OriginalBookingId,RequestId),
          CONSTRAINT CK_RescheduleApplied_Amounts CHECK(EffectiveWalletRial>=0 AND EffectiveGatewayRial>=0)
        );
        CREATE INDEX IX_RescheduleApplied_Offer ON dbo.RescheduleApplied(TargetOfferId);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        IF EXISTS(SELECT TOP 1 1 FROM dbo.RescheduleApplied)
            THROW 51122, 'Keep the applied change schema; rollback would lose financial allocation history.', 1;
        DROP TABLE dbo.RescheduleApplied;
        """);
}
