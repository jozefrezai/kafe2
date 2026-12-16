using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Persistence.Migrations;

[DbContext(typeof(KafeDbContext))]
[Migration("20261214081500_AddSimulatedRescheduleGateway")]
public sealed class AddSimulatedRescheduleGateway : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE dbo.RescheduleGatewayReceipts(
          Id uniqueidentifier NOT NULL PRIMARY KEY,
          OriginalBookingId uniqueidentifier NOT NULL, RequestId uniqueidentifier NOT NULL,
          PurchaseId uniqueidentifier NOT NULL REFERENCES dbo.Purchases(Id),
          PayerId uniqueidentifier NOT NULL REFERENCES dbo.AspNetUsers(Id),
          ExpectedRial bigint NOT NULL, StartedUtc datetimeoffset NOT NULL,
          State int NOT NULL, ProviderReference nvarchar(160) NULL, ObservedUtc datetimeoffset NULL,
          Disposition int NULL, DocumentId uniqueidentifier NULL REFERENCES dbo.LedgerDocuments(Id),
          CONSTRAINT UQ_RescheduleGateway_Request UNIQUE(OriginalBookingId,RequestId),
          CONSTRAINT FK_RescheduleGateway_Quote FOREIGN KEY(OriginalBookingId,RequestId)
              REFERENCES dbo.RescheduleFinancialQuotes(OriginalBookingId,RequestId),
          CONSTRAINT CK_RescheduleGateway_State CHECK(
            ExpectedRial>0 AND State IN(2,3,4) AND
            ((State=3 AND ProviderReference IS NOT NULL AND ObservedUtc IS NOT NULL) OR
              (State<>3 AND ProviderReference IS NULL AND ObservedUtc IS NULL)) AND
            ((Disposition IS NULL AND DocumentId IS NULL) OR (State=3 AND Disposition IN(1,2) AND DocumentId IS NOT NULL))
          )
        );
        CREATE UNIQUE INDEX IX_RescheduleGateway_ProviderReference ON dbo.RescheduleGatewayReceipts(ProviderReference)
          WHERE ProviderReference IS NOT NULL;
        CREATE INDEX IX_RescheduleGateway_Purchase ON dbo.RescheduleGatewayReceipts(PurchaseId,State,Disposition);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        IF EXISTS(SELECT TOP 1 1 FROM dbo.RescheduleGatewayReceipts)
            THROW 51123, 'Keep the gateway receipt schema; rollback would lose receipt evidence.', 1;
        DROP TABLE dbo.RescheduleGatewayReceipts;
        """);
}
