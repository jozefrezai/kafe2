using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.RestaurantWeb.Migrations;

[DbContext(typeof(KafeRestaurantWebDbContext))]
[Migration("20261215073700_RestaurantAnalyticsBudget")]
public sealed class RestaurantAnalyticsBudget : Migration
{
    protected override void Up(MigrationBuilder m)
    {
        m.Sql("""
            CREATE TABLE v3.ModelSecretSlots(
                Id uniqueidentifier NOT NULL,
                VaultKind tinyint NOT NULL,
                LocatorId uniqueidentifier NOT NULL,
                RetiredUtc datetimeoffset NULL,
                CONSTRAINT PK_V3_ModelSecretSlots PRIMARY KEY(Id),
                CONSTRAINT UQ_V3_ModelSecretSlots_Locator UNIQUE(VaultKind,LocatorId),
                CONSTRAINT CK_V3_ModelSecretSlots_Vault CHECK(VaultKind IN(1,2) AND LocatorId<>'00000000-0000-0000-0000-000000000000')
            );
            CREATE TABLE v3.ModelPromptVersions(
                Id uniqueidentifier NOT NULL,
                Purpose tinyint NOT NULL,
                Revision int NOT NULL,
                TemplateArtifactId uniqueidentifier NOT NULL,
                TemplateDigest binary(32) NOT NULL,
                CreatedUtc datetimeoffset NOT NULL,
                CONSTRAINT PK_V3_ModelPromptVersions PRIMARY KEY(Id),
                CONSTRAINT UQ_V3_ModelPromptVersions_Stream UNIQUE(Purpose,Revision),
                CONSTRAINT UQ_V3_ModelPromptVersions_Scope UNIQUE(Purpose,Id),
                CONSTRAINT CK_V3_ModelPromptVersions_Params CHECK(Purpose IN(1,2,3) AND Revision>0 AND DATEPART(TZOFFSET,CreatedUtc)=0)
            );
            CREATE TABLE v3.ModelProviderRevisions(
                Id uniqueidentifier NOT NULL,
                BranchId uniqueidentifier NOT NULL,
                Purpose tinyint NOT NULL,
                ProviderCode varchar(40) COLLATE Latin1_General_100_BIN2 NOT NULL,
                ModelCode varchar(100) COLLATE Latin1_General_100_BIN2 NOT NULL,
                Revision int NOT NULL,
                Priority tinyint NOT NULL,
                PromptVersionId uniqueidentifier NOT NULL,
                SecretSlotId uniqueidentifier NULL,
                DailyRialCap bigint NOT NULL,
                DailyUnitCap bigint NOT NULL,
                MaxRialPerCall bigint NOT NULL,
                RetentionDays smallint NOT NULL,
                SandboxOnly bit NOT NULL CONSTRAINT DF_V3_ModelProviderRevisions_Sandbox DEFAULT(1),
                CONSTRAINT PK_V3_ModelProviderRevisions PRIMARY KEY(Id),
                CONSTRAINT UQ_V3_ModelProviderRevisions_Stream UNIQUE(BranchId,Purpose,ProviderCode,Revision),
                CONSTRAINT UQ_V3_ModelProviderRevisions_Branch UNIQUE(BranchId,Id),
                CONSTRAINT UQ_V3_ModelProviderRevisions_Budget UNIQUE(Id,DailyRialCap,DailyUnitCap),
                CONSTRAINT UQ_V3_ModelProviderRevisions_Retention UNIQUE(Id,RetentionDays,MaxRialPerCall),
                CONSTRAINT FK_V3_ModelProviderRevisions_Branch FOREIGN KEY(BranchId) REFERENCES dbo.Branches(Id),
                CONSTRAINT FK_V3_ModelProviderRevisions_Prompt FOREIGN KEY(Purpose,PromptVersionId) REFERENCES v3.ModelPromptVersions(Purpose,Id),
                CONSTRAINT FK_V3_ModelProviderRevisions_Secret FOREIGN KEY(SecretSlotId) REFERENCES v3.ModelSecretSlots(Id),
                CONSTRAINT CK_V3_ModelProviderRevisions_Code CHECK(LEN(ProviderCode)>0 AND ProviderCode NOT LIKE '%[^a-z0-9-]%'
                      AND LEN(ModelCode)>0 AND ModelCode NOT LIKE '%[^a-zA-Z0-9_.:/-]%'),
                CONSTRAINT CK_V3_ModelProviderRevisions_DisabledLive CHECK(SandboxOnly=1),
                CONSTRAINT CK_V3_ModelProviderRevisions_Bounds CHECK(Priority BETWEEN 0 AND 99 AND Revision>0
                    AND MaxRialPerCall BETWEEN 0 AND DailyRialCap AND DailyRialCap BETWEEN 0 AND 1000000000000
                    AND DailyUnitCap BETWEEN 1 AND 1000000000 AND RetentionDays BETWEEN 1 AND 90)
            );
            CREATE TABLE v3.ModelUsageDays(
                ProviderRevisionId uniqueidentifier NOT NULL,
                UtcDay date NOT NULL,
                DailyRialCap bigint NOT NULL,
                DailyUnitCap bigint NOT NULL,
                ReservedRial bigint NOT NULL,
                SpentRial bigint NOT NULL,
                ReservedUnits bigint NOT NULL,
                UsedUnits bigint NOT NULL,
                RowVersion rowversion NOT NULL,
                CONSTRAINT PK_V3_ModelUsageDays PRIMARY KEY(ProviderRevisionId,UtcDay),
                CONSTRAINT FK_V3_ModelUsageDays_Budget FOREIGN KEY(ProviderRevisionId,DailyRialCap,DailyUnitCap)
                    REFERENCES v3.ModelProviderRevisions(Id,DailyRialCap,DailyUnitCap),
                CONSTRAINT CK_V3_ModelUsageDays_Caps CHECK(ReservedRial>=0 AND SpentRial>=0 AND ReservedUnits>=0 AND UsedUnits>=0
                    AND CONVERT(decimal(38,0),ReservedRial)+SpentRial<=DailyRialCap AND CONVERT(decimal(38,0),ReservedUnits)+UsedUnits<=DailyUnitCap)
            );
            CREATE TABLE v3.ModelAttemptEvents(
                Id uniqueidentifier NOT NULL,
                ProviderRevisionId uniqueidentifier NOT NULL,
                RequestKey uniqueidentifier NOT NULL,
                UtcDay date NOT NULL,
                RecordedUtc datetimeoffset NOT NULL,
                DeleteAfterUtc datetimeoffset NOT NULL,
                RetentionDays smallint NOT NULL,
                MaxRialPerCall bigint NOT NULL,
                Units int NOT NULL,
                CostRial bigint NOT NULL,
                Outcome tinyint NOT NULL,
                ErrorCode tinyint NULL,
                CONSTRAINT PK_V3_ModelAttemptEvents PRIMARY KEY(Id),
                CONSTRAINT UQ_V3_ModelAttemptEvents_Request UNIQUE(ProviderRevisionId,RequestKey),
                CONSTRAINT FK_V3_ModelAttemptEvents_Usage FOREIGN KEY(ProviderRevisionId,UtcDay) REFERENCES v3.ModelUsageDays(ProviderRevisionId,UtcDay),
                CONSTRAINT FK_V3_ModelAttemptEvents_Retention FOREIGN KEY(ProviderRevisionId,RetentionDays,MaxRialPerCall) REFERENCES v3.ModelProviderRevisions(Id,RetentionDays,MaxRialPerCall),
                CONSTRAINT CK_V3_ModelAttemptEvents_Retention CHECK(DATEPART(TZOFFSET,RecordedUtc)=0 AND DATEPART(TZOFFSET,DeleteAfterUtc)=0
                    AND CONVERT(date,RecordedUtc)=UtcDay AND DeleteAfterUtc=DATEADD(day,RetentionDays,RecordedUtc)),
                CONSTRAINT CK_V3_ModelAttemptEvents_Result CHECK(Units>=0 AND CostRial BETWEEN 0 AND MaxRialPerCall
                    AND ((Outcome=1 AND ErrorCode IS NULL) OR (Outcome IN(2,3,4) AND ErrorCode IS NOT NULL AND ErrorCode BETWEEN 1 AND 8)))
            );
            CREATE INDEX IX_V3_ModelAttemptEvents_DeleteAfter ON v3.ModelAttemptEvents(DeleteAfterUtc,Id);
            CREATE TABLE v3.RestaurantAnalyticsDays(
                BranchId uniqueidentifier NOT NULL,
                UtcDay date NOT NULL,
                Reservations int NOT NULL,
                CompletedVisits int NOT NULL,
                RevenueRial bigint NOT NULL,
                DeleteAfterUtc datetimeoffset NOT NULL,
                CONSTRAINT PK_V3_RestaurantAnalyticsDays PRIMARY KEY(BranchId,UtcDay),
                CONSTRAINT FK_V3_RestaurantAnalyticsDays_Branch FOREIGN KEY(BranchId) REFERENCES dbo.Branches(Id),
                CONSTRAINT CK_V3_RestaurantAnalyticsDays_Aggregates CHECK(Reservations>=0 AND CompletedVisits BETWEEN 0 AND Reservations AND RevenueRial>=0),
                CONSTRAINT CK_V3_RestaurantAnalyticsDays_Retention CHECK(DATEPART(TZOFFSET,DeleteAfterUtc)=0 AND
                    DeleteAfterUtc=TODATETIMEOFFSET(CONVERT(datetime2,DATEADD(day,90,UtcDay)),'+00:00'))
            );
            CREATE INDEX IX_V3_RestaurantAnalyticsDays_DeleteAfter ON v3.RestaurantAnalyticsDays(DeleteAfterUtc);
            CREATE TABLE v3.ModelDiscountProposals(
                Id uniqueidentifier NOT NULL,
                BranchId uniqueidentifier NOT NULL,
                ProviderRevisionId uniqueidentifier NOT NULL,
                ProposedBasisPoints smallint NOT NULL,
                ReasonCode tinyint NOT NULL,
                ProposedUtc datetimeoffset NOT NULL,
                ExpiresUtc datetimeoffset NOT NULL,
                CONSTRAINT PK_V3_ModelDiscountProposals PRIMARY KEY(Id),
                CONSTRAINT UQ_V3_ModelDiscountProposals_Branch UNIQUE(BranchId,Id),
                CONSTRAINT FK_V3_ModelDiscountProposals_Provider FOREIGN KEY(BranchId,ProviderRevisionId) REFERENCES v3.ModelProviderRevisions(BranchId,Id),
                CONSTRAINT CK_V3_ModelDiscountProposals_Params CHECK(ProposedBasisPoints BETWEEN 1 AND 9999 AND ReasonCode BETWEEN 1 AND 12
                    AND ProposedUtc<ExpiresUtc AND ExpiresUtc<=DATEADD(day,7,ProposedUtc)
                    AND DATEPART(TZOFFSET,ProposedUtc)=0 AND DATEPART(TZOFFSET,ExpiresUtc)=0)
            );
            CREATE TABLE v3.ModelDiscountVotes(
                ProposalId uniqueidentifier NOT NULL,
                BranchId uniqueidentifier NOT NULL,
                OwnerId uniqueidentifier NOT NULL,
                Vote tinyint NOT NULL,
                VotedUtc datetimeoffset NOT NULL,
                CONSTRAINT PK_V3_ModelDiscountVotes PRIMARY KEY(ProposalId),
                CONSTRAINT FK_V3_ModelDiscountVotes_Proposal FOREIGN KEY(BranchId,ProposalId) REFERENCES v3.ModelDiscountProposals(BranchId,Id),
                CONSTRAINT FK_V3_ModelDiscountVotes_Owner FOREIGN KEY(OwnerId) REFERENCES dbo.AspNetUsers(Id),
                CONSTRAINT CK_V3_ModelDiscountVotes_Params CHECK(Vote IN(1,2) AND DATEPART(TZOFFSET,VotedUtc)=0)
            );
            """);
        m.Sql("""
            CREATE VIEW v3.RestaurantAnalyticsReadSummary AS
                SELECT BranchId,UtcDay,Reservations,CompletedVisits,RevenueRial
                FROM v3.RestaurantAnalyticsDays
                WHERE DeleteAfterUtc>SYSUTCDATETIME();
            """);
        m.Sql("""
            CREATE TRIGGER v3.TR_ModelDiscountVotes_MatchOwner ON v3.ModelDiscountVotes AFTER INSERT,UPDATE
            AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS(SELECT 1 FROM inserted i JOIN v3.ModelDiscountProposals p ON p.Id=i.ProposalId AND p.BranchId=i.BranchId
                          JOIN dbo.Branches b ON b.Id=i.BranchId JOIN dbo.Businesses z ON z.Id=b.BusinessId
                          WHERE b.Id<>p.BranchId OR z.OwnerId<>i.OwnerId OR i.VotedUtc<p.ProposedUtc OR i.VotedUtc>=p.ExpiresUtc)
                    THROW 51285, 'Only the branch owner can decide a pending suggestion within its validity window.', 1;
            END
            """);
    }

    protected override void Down(MigrationBuilder m) => m.Sql("""
        DROP VIEW v3.RestaurantAnalyticsReadSummary;
        DROP TABLE v3.ModelDiscountVotes;
        DROP TABLE v3.ModelDiscountProposals;
        DROP TABLE v3.RestaurantAnalyticsDays;
        DROP TABLE v3.ModelAttemptEvents;
        DROP TABLE v3.ModelUsageDays;
        DROP TABLE v3.ModelProviderRevisions;
        DROP TABLE v3.ModelPromptVersions;
        DROP TABLE v3.ModelSecretSlots;
        """);
}
