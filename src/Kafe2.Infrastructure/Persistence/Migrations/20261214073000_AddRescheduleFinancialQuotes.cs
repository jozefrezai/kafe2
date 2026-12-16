using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Persistence.Migrations;

[DbContext(typeof(KafeDbContext))]
[Migration("20261214073000_AddRescheduleFinancialQuotes")]
public sealed class AddRescheduleFinancialQuotes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE dbo.RescheduleFinancialQuotes(
            OriginalBookingId uniqueidentifier NOT NULL,
            RequestId uniqueidentifier NOT NULL,
            PurchaseId uniqueidentifier NOT NULL REFERENCES dbo.Purchases(Id),
            SourcePaymentId uniqueidentifier NOT NULL REFERENCES dbo.PurchasePayments(Id),
            SourceVersion binary(8) NOT NULL, TargetVersion binary(8) NOT NULL,
            OfferVersion binary(8) NOT NULL,
            NominalRial bigint NOT NULL, OldPayableRial bigint NOT NULL, NewPayableRial bigint NOT NULL,
            NewDiscountBasisPoints int NOT NULL,
            AcceptedUtc datetimeoffset NULL,
            CONSTRAINT PK_RescheduleFinancialQuotes PRIMARY KEY(OriginalBookingId,RequestId),
            CONSTRAINT FK_RescheduleFinancialQuotes_Hold FOREIGN KEY(OriginalBookingId,RequestId)
              REFERENCES dbo.RescheduleHolds(OriginalBookingId,RequestId),
            CONSTRAINT CK_RescheduleFinancialQuotes_Amounts CHECK (
                NominalRial>0 AND OldPayableRial>0 AND OldPayableRial<=NominalRial AND
                NewPayableRial>0 AND NewPayableRial<=NominalRial AND NewDiscountBasisPoints BETWEEN 1 AND 9999
            )
        );
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        IF EXISTS(SELECT TOP 1 1 FROM dbo.RescheduleFinancialQuotes)
            THROW 51121, 'Keep the quote schema; rollback would lose the recorded financial terms.', 1;
        DROP TABLE dbo.RescheduleFinancialQuotes;
        """);
}
