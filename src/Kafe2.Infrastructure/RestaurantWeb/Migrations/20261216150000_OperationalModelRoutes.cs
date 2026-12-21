using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.RestaurantWeb.Migrations;

[DbContext(typeof(KafeRestaurantWebDbContext))]
[Migration("20261216150000_OperationalModelRoutes")]
public sealed class OperationalModelRoutesMigration : Migration
{
    protected override void Up(MigrationBuilder m)
    {
        m.Sql("""
            CREATE TABLE v3.OperationalModelRoutes(
                Id uniqueidentifier NOT NULL CONSTRAINT PK_V3_OperationalModelRoutes PRIMARY KEY,
                BranchId uniqueidentifier NOT NULL REFERENCES dbo.Branches(Id),
                Purpose tinyint NOT NULL, Provider tinyint NOT NULL, Revision int NOT NULL,
                State tinyint NOT NULL DEFAULT(0),
                Model nvarchar(100) NOT NULL, PromptRevisionId uniqueidentifier NOT NULL,
                Prompt nvarchar(max) NOT NULL, CloudflareAccount nvarchar(32) NULL,
                Priority tinyint NOT NULL, DailyUnits bigint NOT NULL, DailyRial bigint NOT NULL,
                MonthlyRial bigint NOT NULL, PerCallRial bigint NOT NULL,
                SlotId uniqueidentifier NOT NULL, LocatorId uniqueidentifier NOT NULL,
                Envelope nvarchar(max) NULL,
                VerifiedUtc datetimeoffset NULL, ValidUntilUtc datetimeoffset NULL,
                PromptSha256 varchar(64) NULL, EnvelopeSha256 varchar(64) NULL,
                CONSTRAINT UQ_V3_OperationalModelRoutes_Revision UNIQUE(BranchId,Purpose,Provider,Revision),
                CONSTRAINT CK_V3_OperationalModelRoutes_Scope CHECK(
                    Purpose BETWEEN 1 AND 3 AND Provider BETWEEN 1 AND 5 AND Revision>0 AND
                    State BETWEEN 0 AND 3 AND DATALENGTH(Prompt) BETWEEN 2 AND 8192 AND (Envelope IS NULL OR DATALENGTH(Envelope)<=8192) AND Priority<=99 AND DailyUnits BETWEEN 1 AND 1000000000 AND
                    DailyRial BETWEEN 0 AND 1000000000000 AND MonthlyRial BETWEEN DailyRial AND 1000000000000 AND
                    PerCallRial BETWEEN 0 AND DailyRial),
                CONSTRAINT CK_V3_OperationalModelRoutes_Receipt CHECK(
                    (State=2 AND Envelope IS NOT NULL AND LEN(Envelope)>0 AND VerifiedUtc IS NOT NULL AND
                        ValidUntilUtc IS NOT NULL AND ValidUntilUtc>VerifiedUtc AND
                        PromptSha256 IS NOT NULL AND LEN(PromptSha256)=64 AND
                        EnvelopeSha256 IS NOT NULL AND LEN(EnvelopeSha256)=64)
                    OR (State<>2 AND VerifiedUtc IS NULL AND ValidUntilUtc IS NULL AND
                        PromptSha256 IS NULL AND EnvelopeSha256 IS NULL))
            );
            """);
        m.Sql("""
            CREATE TRIGGER v3.TR_OperationalModelRoutes_AppendOnly ON v3.OperationalModelRoutes
            AFTER UPDATE, DELETE AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS(SELECT 1 FROM deleted)
                    THROW 51310, 'Operational model route history must stay immutable.', 1;
            END;
            """);
    }

    protected override void Down(MigrationBuilder m)=>m.Sql("""
        IF EXISTS(SELECT 1 FROM v3.OperationalModelRoutes)
            THROW 51311, 'Operational model route history requires an explicit archive before rollback.', 1;
        DROP TABLE v3.OperationalModelRoutes;
        """);
}
