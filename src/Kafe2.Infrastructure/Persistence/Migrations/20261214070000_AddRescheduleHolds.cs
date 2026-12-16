using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Persistence.Migrations;

[DbContext(typeof(KafeDbContext))]
[Migration("20261214070000_AddRescheduleHolds")]
public sealed class AddRescheduleHolds : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE dbo.RescheduleHolds(
          OriginalBookingId uniqueidentifier NOT NULL REFERENCES dbo.Bookings(Id),
          RequestId uniqueidentifier NOT NULL,
          TargetBookingId uniqueidentifier NOT NULL REFERENCES dbo.Bookings(Id),
          TargetOfferId uniqueidentifier NOT NULL REFERENCES dbo.BranchOffers(Id),
          DifferenceRial bigint NOT NULL,
          QuoteJson nvarchar(2000) NOT NULL,
          CONSTRAINT PK_RescheduleHolds PRIMARY KEY (OriginalBookingId, RequestId),
          CONSTRAINT UQ_RescheduleHolds_Target UNIQUE (TargetBookingId),
          CONSTRAINT CK_RescheduleHolds_NotOriginal CHECK (OriginalBookingId <> TargetBookingId)
        );
        CREATE INDEX IX_RescheduleHolds_Offer ON dbo.RescheduleHolds(TargetOfferId);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        IF EXISTS(SELECT TOP 1 1 FROM dbo.RescheduleHolds)
            THROW 51120, 'Keep the hold schema; rollback would lose reschedule history.', 1;
        DROP TABLE dbo.RescheduleHolds;
        """);
}
