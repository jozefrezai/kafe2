using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.RestaurantWeb.Migrations;

[DbContext(typeof(KafeRestaurantWebDbContext))]
[Migration("20261216133000_ModelOperationalBudgetLedger")]
public sealed class ModelOperationalBudgetLedgerMigration : Migration
{
    protected override void Up(MigrationBuilder m)
    {
        m.Sql("""
      CREATE TABLE v3.ModelOperationalBudgetPolicies(
        Id uniqueidentifier NOT NULL CONSTRAINT PK_V3_OperationalBudgetPolicies PRIMARY KEY,
        BranchId uniqueidentifier NOT NULL REFERENCES dbo.Branches(Id),
        Purpose tinyint NOT NULL, Revision int NOT NULL,
        Enabled bit NOT NULL DEFAULT(0),
        DailyRial bigint NOT NULL, MonthlyRial bigint NOT NULL,
        DailyUnits int NOT NULL, MonthlyUnits int NOT NULL,
        CONSTRAINT UQ_V3_OperationalBudgetPolicies_Revision UNIQUE(BranchId,Purpose,Revision),
        CONSTRAINT UQ_V3_OperationalBudgetPolicies_Scope UNIQUE(Id,BranchId,Purpose),
        CONSTRAINT CK_V3_OperationalBudgetPolicies_Bounds CHECK(Purpose BETWEEN 1 AND 3 AND Revision>0 AND
          DailyRial BETWEEN 0 AND 1000000000000 AND MonthlyRial BETWEEN DailyRial AND 1000000000000 AND
          DailyUnits BETWEEN 1 AND 1000000000 AND MonthlyUnits BETWEEN DailyUnits AND 1000000000)
      );
      CREATE TABLE v3.ModelOperationalBudgetLeases(
        Id uniqueidentifier NOT NULL CONSTRAINT PK_V3_ModelOperationalBudgetLeases PRIMARY KEY,
        PolicyId uniqueidentifier NOT NULL, BranchId uniqueidentifier NOT NULL, Purpose tinyint NOT NULL,
        RouteRevisionId uniqueidentifier NOT NULL, RequestId uniqueidentifier NOT NULL, AttemptNo tinyint NOT NULL,
        ReservedUtc datetimeoffset NOT NULL, UtcDay date NOT NULL,
        ReservedUnits int NOT NULL, ReservedRial bigint NOT NULL,
        ClaimedUtc datetimeoffset NULL, CompletedUtc datetimeoffset NULL,
        Outcome tinyint NULL, UsedUnits int NULL, SpentRial bigint NULL,
        CONSTRAINT FK_V3_OperationalBudgetLeases_Scope FOREIGN KEY(PolicyId,BranchId,Purpose)
          REFERENCES v3.ModelOperationalBudgetPolicies(Id,BranchId,Purpose),
        CONSTRAINT UQ_V3_OperationalBudgetLeases_Attempt UNIQUE(BranchId,Purpose,RequestId,AttemptNo),
        CONSTRAINT CK_V3_OperationalBudgetLeases_Reservation CHECK(AttemptNo IN(1,2) AND
          UtcDay=CONVERT(date,ReservedUtc) AND DATEPART(TZOFFSET,ReservedUtc)=0 AND
          ReservedUnits BETWEEN 2 AND 65536 AND ReservedRial BETWEEN 0 AND 1000000000000 AND
          (ClaimedUtc IS NULL OR (ClaimedUtc>=ReservedUtc AND ClaimedUtc<=DATEADD(second,30,ReservedUtc)))),
        CONSTRAINT CK_V3_OperationalBudgetLeases_Settlement CHECK(
          (Outcome IS NULL AND UsedUnits IS NULL AND SpentRial IS NULL AND CompletedUtc IS NULL) OR
          (Outcome IS NOT NULL AND UsedUnits IS NOT NULL AND SpentRial IS NOT NULL AND CompletedUtc IS NOT NULL AND
          DATEPART(TZOFFSET,CompletedUtc)=0 AND CompletedUtc>=COALESCE(ClaimedUtc,ReservedUtc) AND
          UsedUnits BETWEEN 0 AND ReservedUnits AND SpentRial BETWEEN 0 AND ReservedRial AND
          ((Outcome=1 AND ClaimedUtc IS NOT NULL) OR
           (Outcome=2 AND ClaimedUtc IS NOT NULL AND UsedUnits=ReservedUnits AND SpentRial=ReservedRial) OR
           (Outcome=3 AND ClaimedUtc IS NULL AND UsedUnits=0 AND SpentRial=0 AND
             CompletedUtc>DATEADD(second,30,ReservedUtc)))))
      );
      CREATE INDEX IX_V3_ModelOperationalBudgetLeases_Usage ON v3.ModelOperationalBudgetLeases(BranchId,Purpose,UtcDay)
        INCLUDE (ReservedUnits,ReservedRial,UsedUnits,SpentRial);
      """);
        m.Sql("""
          CREATE TRIGGER v3.TR_OperationalBudgetPolicies_AppendOnly ON v3.ModelOperationalBudgetPolicies
          AFTER UPDATE,DELETE AS
          BEGIN
            SET NOCOUNT ON;
            IF EXISTS(SELECT 1 FROM deleted)
              THROW 51306, 'Create a new operational budget policy revision.', 1;
          END;
          """);
        m.Sql("""
          CREATE TRIGGER v3.TR_OperationalBudgetLeases_Transitions ON v3.ModelOperationalBudgetLeases
          AFTER UPDATE,DELETE AS
          BEGIN
            SET NOCOUNT ON;
            IF EXISTS(
              SELECT 1 FROM deleted d LEFT JOIN inserted i ON i.Id=d.Id
              WHERE i.Id IS NULL OR d.CompletedUtc IS NOT NULL OR (d.ClaimedUtc IS NOT NULL AND
                (i.ClaimedUtc IS NULL OR i.ClaimedUtc<>d.ClaimedUtc))
                OR i.PolicyId<>d.PolicyId OR i.BranchId<>d.BranchId OR i.Purpose<>d.Purpose OR
                i.RouteRevisionId<>d.RouteRevisionId OR i.RequestId<>d.RequestId OR i.AttemptNo<>d.AttemptNo OR
                i.ReservedUtc<>d.ReservedUtc OR i.UtcDay<>d.UtcDay OR i.ReservedUnits<>d.ReservedUnits OR i.ReservedRial<>d.ReservedRial)
                THROW 51307, 'Operational model budget history is immutable.', 1;
          END;
          """);
    }
    protected override void Down(MigrationBuilder m)=>m.Sql("""
      IF EXISTS(SELECT 1 FROM v3.ModelOperationalBudgetLeases) OR EXISTS(SELECT 1 FROM v3.ModelOperationalBudgetPolicies)
          THROW 51305, 'Operational model budget history requires an explicit archive before rollback.', 1;
      DROP TABLE v3.ModelOperationalBudgetLeases;
      DROP TABLE v3.ModelOperationalBudgetPolicies;
      """);
}
