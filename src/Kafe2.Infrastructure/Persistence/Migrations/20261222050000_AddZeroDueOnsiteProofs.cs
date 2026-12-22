using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Persistence.Migrations;

[DbContext(typeof(KafeDbContext))]
[Migration("20261222050000_AddZeroDueOnsiteProofs")]
public sealed class AddZeroDueOnsiteProofs : Migration
{
    protected override void Up(MigrationBuilder m)
    {
        m.Sql("""
            CREATE TABLE dbo.ZeroDueOnsiteProofs(
                PaymentId uniqueidentifier NOT NULL CONSTRAINT PK_ZeroDueOnsiteProofs PRIMARY KEY REFERENCES dbo.PurchasePayments(Id),
                PurchaseId uniqueidentifier NOT NULL REFERENCES dbo.Purchases(Id),
                BookingId uniqueidentifier NOT NULL REFERENCES dbo.Bookings(Id),
                RecordedUtc datetimeoffset(7) NOT NULL
            );
            CREATE INDEX IX_ZeroDueOnsiteProofs_Purchase ON dbo.ZeroDueOnsiteProofs(PurchaseId);
            """);
        m.Sql("""
            CREATE TRIGGER dbo.TR_ZeroDueOnsiteProofs_AppendOnly ON dbo.ZeroDueOnsiteProofs
            INSTEAD OF UPDATE, DELETE AS
            BEGIN
                THROW 51159,'Zero-due onsite proof is append-only.',1;
            END;
            """);
    }
    protected override void Down(MigrationBuilder m)=>m.Sql("""
        IF EXISTS(SELECT 1 FROM dbo.ZeroDueOnsiteProofs)
            THROW 51160,'Preserve zero-due onsite history before rollback.',1;
        DROP TABLE dbo.ZeroDueOnsiteProofs;
        """);
}
