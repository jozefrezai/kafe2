using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.RestaurantWeb.Migrations;

[DbContext(typeof(KafeRestaurantWebDbContext))]
[Migration("20261216113000_SandboxModelDispatchClaim")]
public sealed class SandboxModelDispatchClaim : Migration
{
    protected override void Up(MigrationBuilder m)
    {
        m.Sql("ALTER TABLE v3.SandboxModelBudgetReservations ADD DispatchClaimedUtc datetimeoffset NULL;");
        m.Sql("""
            ALTER TABLE v3.SandboxModelBudgetReservations ADD CONSTRAINT CK_V3_SandboxModelReservation_Dispatch
                CHECK(DispatchClaimedUtc IS NULL OR (DispatchClaimedUtc>=ReservedUtc
                    AND DispatchClaimedUtc<=DATEADD(second,30,ReservedUtc)
                    AND DATEPART(TZOFFSET,DispatchClaimedUtc)=0
                    AND (SettledUtc IS NULL OR SettledUtc>=DispatchClaimedUtc)));
            """);
    }

    protected override void Down(MigrationBuilder m)
    {
        m.Sql("""
            IF EXISTS(SELECT 1 FROM v3.SandboxModelBudgetReservations WITH(TABLOCKX,HOLDLOCK)
                WHERE DispatchClaimedUtc IS NOT NULL AND SettledUtc IS NULL)
                THROW 51296, 'Resolve claimed synthetic dispatches before rollback.',1;
            """);
        m.Sql("ALTER TABLE v3.SandboxModelBudgetReservations DROP CONSTRAINT CK_V3_SandboxModelReservation_Dispatch;");
        m.Sql("ALTER TABLE v3.SandboxModelBudgetReservations DROP COLUMN DispatchClaimedUtc;");
    }
}
