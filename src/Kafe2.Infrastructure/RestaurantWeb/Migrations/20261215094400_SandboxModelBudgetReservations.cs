using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.RestaurantWeb.Migrations;

[DbContext(typeof(KafeRestaurantWebDbContext))]
[Migration("20261215094400_SandboxModelBudgetReservations")]
public sealed class SandboxModelBudgetReservations : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        CREATE TABLE v3.SandboxModelBudgetReservations(
            Id uniqueidentifier NOT NULL PRIMARY KEY,
            BranchId uniqueidentifier NOT NULL,
            Purpose tinyint NOT NULL,
            RequestId uniqueidentifier NOT NULL,
            AttemptNo tinyint NOT NULL,
            ProviderRevisionId uniqueidentifier NOT NULL,
            UtcDay date NOT NULL,
            ReservedUtc datetimeoffset NOT NULL,
            ReservedRial bigint NOT NULL,
            ReservedUnits int NOT NULL,
            SettledUtc datetimeoffset NULL,
            CONSTRAINT UQ_V3_SandboxModelReservation_Request UNIQUE(BranchId,Purpose,RequestId,AttemptNo),
            CONSTRAINT FK_V3_SandboxModelReservation_Revision FOREIGN KEY(BranchId,ProviderRevisionId)
                REFERENCES v3.ModelProviderRevisions(BranchId,Id),
            CONSTRAINT FK_V3_SandboxModelReservation_Day FOREIGN KEY(ProviderRevisionId,UtcDay)
                REFERENCES v3.ModelUsageDays(ProviderRevisionId,UtcDay),
            CONSTRAINT CK_V3_SandboxModelReservation_Bounds CHECK(Purpose BETWEEN 1 AND 3 AND AttemptNo BETWEEN 1 AND 2
                AND ReservedRial>=0 AND ReservedUnits>0 AND CONVERT(date,ReservedUtc)=UtcDay
                AND DATEPART(TZOFFSET,ReservedUtc)=0 AND (SettledUtc IS NULL OR (SettledUtc>=ReservedUtc AND DATEPART(TZOFFSET,SettledUtc)=0)))
        );
        """);

    protected override void Down(MigrationBuilder m) => m.Sql("""
        IF EXISTS(SELECT 1 FROM v3.SandboxModelBudgetReservations WHERE SettledUtc IS NULL)
            THROW 51294, 'Resolve synthetic budget reservations before rollback.',1;
        DROP TABLE v3.SandboxModelBudgetReservations;
        """);
}
