using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.RestaurantWeb.Migrations;

[DbContext(typeof(KafeRestaurantWebDbContext))]
[Migration("20261215103500_CentralDirectReservationHolds")]
public sealed class CentralDirectReservationHolds : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        CREATE TABLE v3.CentralDirectReservationHolds(
            BookingId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.Bookings(Id),
            CustomerId uniqueidentifier NOT NULL REFERENCES dbo.AspNetUsers(Id),
            OfferId uniqueidentifier NOT NULL REFERENCES dbo.BranchOffers(Id),
            RequestId uniqueidentifier NOT NULL,
            CONSTRAINT UQ_V3_CentralDirectReservationRequest UNIQUE(CustomerId,RequestId)
        );
        """);

    protected override void Down(MigrationBuilder m) => m.Sql("""
        IF EXISTS(SELECT 1 FROM v3.CentralDirectReservationHolds h JOIN dbo.Bookings b ON b.Id=h.BookingId WHERE b.State=1)
            THROW 51295, 'Resolve direct reservation holds before rollback.',1;
        DROP TABLE v3.CentralDirectReservationHolds;
        """);
}
