using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.RestaurantWeb.Migrations;

[DbContext(typeof(KafeRestaurantWebDbContext))]
[Migration("20261215075000_WebConsentAndPublishedIntegrity")]
public sealed class WebConsentAndPublishedIntegrity : Migration
{
    protected override void Up(MigrationBuilder m)
    {
        m.Sql("""
            CREATE TABLE v3.WebLocationConsentHistory(
                CustomerId uniqueidentifier NOT NULL REFERENCES dbo.AspNetUsers(Id),
                Revision int NOT NULL,
                PolicyRevision int NOT NULL,
                RequestId uniqueidentifier NOT NULL,
                IsAllowed bit NOT NULL,
                RecordedUtc datetimeoffset NOT NULL,
                CONSTRAINT PK_V3_WebLocationConsentHistory PRIMARY KEY(CustomerId,Revision),
                CONSTRAINT UQ_V3_WebLocationConsentHistory_Request UNIQUE(CustomerId,RequestId),
                CONSTRAINT CK_V3_WebLocationConsentHistory_Positive CHECK(Revision>0 AND PolicyRevision>0 AND DATEPART(TZOFFSET,RecordedUtc)=0)
            );
            """);
        m.Sql("""
            CREATE VIEW v3.WebLocationConsentLatest AS
                SELECT CustomerId,PolicyRevision,IsAllowed,RecordedUtc
                FROM v3.WebLocationConsentHistory c
                WHERE NOT EXISTS(SELECT 1 FROM v3.WebLocationConsentHistory n WHERE n.CustomerId=c.CustomerId AND n.Revision>c.Revision);
            """);
        m.Sql("""
            CREATE TRIGGER v3.TR_WebLocationConsentHistory_Changes ON v3.WebLocationConsentHistory AFTER INSERT,UPDATE,DELETE
            AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS(SELECT 1 FROM deleted) THROW 51350, 'Consent history is append-only.',1;
                IF EXISTS(SELECT 1 FROM inserted i WHERE i.Revision<>1 AND NOT EXISTS(
                    SELECT 1 FROM v3.WebLocationConsentHistory p WITH(UPDLOCK,HOLDLOCK)
                    WHERE p.CustomerId=i.CustomerId AND p.Revision=i.Revision-1 AND p.PolicyRevision<=i.PolicyRevision AND p.RecordedUtc<=i.RecordedUtc))
                    THROW 51351, 'Consent revisions must follow the prior version and policy.',1;
            END
            """);
        m.Sql("""
            CREATE TRIGGER v3.TR_RestaurantSeatPlacements_DraftOnly ON v3.RestaurantSeatPlacements AFTER INSERT,UPDATE,DELETE
            AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS(SELECT 1 FROM (SELECT PlanVersionId FROM inserted UNION SELECT PlanVersionId FROM deleted) a
                          JOIN v3.RestaurantPlanVersions v ON v.Id=a.PlanVersionId WHERE v.State<>1)
                    THROW 51352, 'Published and archived seat geometry may not be changed.',1;
            END
            """);
        m.Sql("""
            CREATE TRIGGER v3.TR_RestaurantPlanFloors_DraftOnly ON v3.RestaurantPlanFloors AFTER INSERT,UPDATE,DELETE
            AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS(SELECT 1 FROM (SELECT PlanVersionId FROM inserted UNION SELECT PlanVersionId FROM deleted) a
                          JOIN v3.RestaurantPlanVersions v ON v.Id=a.PlanVersionId WHERE v.State<>1)
                    THROW 51353, 'Published and archived floor geometry may not be changed.',1;
            END
            """);
        m.Sql("""
            CREATE TRIGGER v3.TR_RestaurantPlanVersions_PublishedIdentity ON v3.RestaurantPlanVersions AFTER UPDATE,DELETE
            AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS(SELECT 1 FROM deleted d LEFT JOIN inserted i ON i.Id=d.Id WHERE d.State<>1
                          AND (i.Id IS NULL OR i.State=1 OR i.Revision<>d.Revision OR i.HallId<>d.HallId OR i.BranchId<>d.BranchId
                               OR i.CreatedUtc<>d.CreatedUtc OR i.PublishedUtc<>d.PublishedUtc
                               OR ISNULL(i.ReplacesVersionId,'00000000-0000-0000-0000-000000000000')<>ISNULL(d.ReplacesVersionId,'00000000-0000-0000-0000-000000000000')))
                    THROW 51354, 'A published revision is historical; only its active or archived status may change.',1;
            END
            """);
        m.Sql("""
            CREATE TRIGGER v3.TR_FinanceBankLines_MatchedImmutable ON v3.FinanceBankLines AFTER UPDATE,DELETE
            AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS(SELECT 1 FROM deleted d JOIN v3.FinanceBankMatches m ON m.BankLineId=d.Id)
                    THROW 51355, 'A matched bank statement line is immutable.',1;
            END
            """);
    }
    protected override void Down(MigrationBuilder m) => m.Sql("""
        DROP TRIGGER v3.TR_FinanceBankLines_MatchedImmutable;
        DROP TRIGGER v3.TR_RestaurantPlanVersions_PublishedIdentity;
        DROP TRIGGER v3.TR_RestaurantPlanFloors_DraftOnly;
        DROP TRIGGER v3.TR_RestaurantSeatPlacements_DraftOnly;
        DROP VIEW v3.WebLocationConsentLatest;
        DROP TABLE v3.WebLocationConsentHistory;
        """);
}
