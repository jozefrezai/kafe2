using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Persistence.Migrations;
[DbContext(typeof(KafeDbContext))]
[Migration("20261214085400_AddLateTableRelease")]
public sealed class AddLateTableRelease : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
      CREATE TABLE dbo.LateTableRelease(
        BookingId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.Bookings(Id),
        ReleasedUtc datetimeoffset NOT NULL, ReclaimedUtc datetimeoffset NULL,
        ReleaseCount int NOT NULL CHECK(ReleaseCount>0),
        CONSTRAINT CK_LateTableRelease_Time CHECK(ReclaimedUtc IS NULL OR ReclaimedUtc>=ReleasedUtc)
      );
      """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
      IF EXISTS(SELECT TOP 1 1 FROM dbo.LateTableRelease)
        THROW 51130, 'Restore or migrate released capacity markers before rollback.', 1;
      DROP TABLE dbo.LateTableRelease;
      """);
}
