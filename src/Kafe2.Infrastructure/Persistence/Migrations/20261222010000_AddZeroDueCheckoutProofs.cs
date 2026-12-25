using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Persistence.Migrations;

[DbContext(typeof(KafeDbContext))]
[Migration("20261222010000_AddZeroDueCheckoutProofs")]
public sealed class AddZeroDueCheckoutProofs : Migration
{
    protected override void Up(MigrationBuilder m)
    {
        m.Sql("""
            CREATE TABLE dbo.ZeroDueCheckoutProofs (
                PaymentId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.PurchasePayments(Id),
                PurchaseId uniqueidentifier NOT NULL UNIQUE REFERENCES dbo.Purchases(Id),
                BookingId uniqueidentifier NOT NULL UNIQUE REFERENCES dbo.Bookings(Id),
                RecordedUtc datetimeoffset(7) NOT NULL
            );
            """);
        m.Sql("""
            EXEC(N'CREATE TRIGGER dbo.TR_ZeroDueCheckoutProofs_AppendOnly
            ON dbo.ZeroDueCheckoutProofs INSTEAD OF UPDATE, DELETE AS
            BEGIN
                THROW 51004, ''Zero-due checkout proof is append only.'', 1;
            END');
            """);
    }

    protected override void Down(MigrationBuilder m) => m.Sql("""
        IF EXISTS (SELECT 1 FROM dbo.ZeroDueCheckoutProofs)
            THROW 51005, 'Cannot discard zero-due checkout history.', 1;
        DROP TABLE dbo.ZeroDueCheckoutProofs;
        """);
}
