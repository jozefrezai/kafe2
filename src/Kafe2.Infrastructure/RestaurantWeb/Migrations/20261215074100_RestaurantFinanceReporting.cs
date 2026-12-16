using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.RestaurantWeb.Migrations;

[DbContext(typeof(KafeRestaurantWebDbContext))]
[Migration("20261215074100_RestaurantFinanceReporting")]
public sealed class RestaurantFinanceReporting : Migration
{
    protected override void Up(MigrationBuilder m)
    {
        m.Sql("""
            CREATE TABLE v3.FinancePeriods(
                Id uniqueidentifier NOT NULL PRIMARY KEY, PersianYear smallint NOT NULL, PersianMonth tinyint NOT NULL,
                StartsUtc datetimeoffset NOT NULL UNIQUE, EndsUtc datetimeoffset NOT NULL, Closed bit NOT NULL DEFAULT(0),
                UNIQUE(PersianYear,PersianMonth),
                CHECK(PersianYear BETWEEN 1300 AND 1600 AND PersianMonth BETWEEN 1 AND 12
                    AND EndsUtc>=DATEADD(day,29,StartsUtc) AND EndsUtc<=DATEADD(day,32,StartsUtc)
                    AND DATEPART(TZOFFSET,StartsUtc)=0 AND DATEPART(TZOFFSET,EndsUtc)=0)
            );
            CREATE TABLE v3.FinanceCategories(
                Id uniqueidentifier NOT NULL PRIMARY KEY, Code varchar(60) NOT NULL UNIQUE, Name nvarchar(120) NOT NULL,
                Kind tinyint NOT NULL CHECK(Kind IN(1,2)), UNIQUE(Id,Kind)
            );
            CREATE TABLE v3.FinanceCostCenters(
                Id uniqueidentifier NOT NULL PRIMARY KEY, BranchId uniqueidentifier NULL REFERENCES dbo.Branches(Id),
                Code varchar(60) NOT NULL UNIQUE, Name nvarchar(120) NOT NULL
            );
            CREATE TABLE v3.FinanceManualItems(
                Id uniqueidentifier NOT NULL PRIMARY KEY, RequestId uniqueidentifier NOT NULL UNIQUE,
                PeriodId uniqueidentifier NOT NULL REFERENCES v3.FinancePeriods(Id), CategoryId uniqueidentifier NOT NULL, CategoryKind tinyint NOT NULL,
                CostCenterId uniqueidentifier NOT NULL REFERENCES v3.FinanceCostCenters(Id),
                RecordedBy uniqueidentifier NOT NULL REFERENCES dbo.AspNetUsers(Id),
                ApprovedBy uniqueidentifier NULL REFERENCES dbo.AspNetUsers(Id), OccurredUtc datetimeoffset NOT NULL,
                AmountRial bigint NOT NULL, State tinyint NOT NULL, RowVersion rowversion NOT NULL,
                FOREIGN KEY(CategoryId,CategoryKind) REFERENCES v3.FinanceCategories(Id,Kind),
                CHECK(AmountRial>0 AND DATEPART(TZOFFSET,OccurredUtc)=0 AND
                    ((State=1 AND ApprovedBy IS NULL) OR (State IN(2,3) AND ApprovedBy IS NOT NULL AND ApprovedBy<>RecordedBy)))
            );
            CREATE TABLE v3.FinanceLedgerClassifications(
                DocumentId uniqueidentifier NOT NULL, LineNumber int NOT NULL,
                CategoryId uniqueidentifier NOT NULL, CategoryKind tinyint NOT NULL, CostCenterId uniqueidentifier NOT NULL REFERENCES v3.FinanceCostCenters(Id),
                ManualItemId uniqueidentifier NULL REFERENCES v3.FinanceManualItems(Id), ClassifiedBy uniqueidentifier NOT NULL REFERENCES dbo.AspNetUsers(Id),
                ClassifiedUtc datetimeoffset NOT NULL CHECK(DATEPART(TZOFFSET,ClassifiedUtc)=0),
                PRIMARY KEY(DocumentId,LineNumber),
                FOREIGN KEY(DocumentId,LineNumber) REFERENCES dbo.LedgerEntries(DocumentId,LineNumber),
                FOREIGN KEY(CategoryId,CategoryKind) REFERENCES v3.FinanceCategories(Id,Kind)
            );
            CREATE UNIQUE INDEX UX_V3_FinanceLedgerClassifications_Manual ON v3.FinanceLedgerClassifications(ManualItemId) WHERE ManualItemId IS NOT NULL;
            CREATE TABLE v3.FinanceBankLines(
                Id uniqueidentifier NOT NULL PRIMARY KEY, BankAccountSlotId uniqueidentifier NOT NULL,
                ImportDigest binary(32) NOT NULL, BookedUtc datetimeoffset NOT NULL, AmountRialSigned bigint NOT NULL,
                UNIQUE(BankAccountSlotId,ImportDigest), CHECK(AmountRialSigned<>0 AND DATEPART(TZOFFSET,BookedUtc)=0)
            );
            CREATE TABLE v3.FinanceBankMatches(
                BankLineId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES v3.FinanceBankLines(Id),
                DocumentId uniqueidentifier NOT NULL, LineNumber int NOT NULL,
                MatchedBy uniqueidentifier NOT NULL REFERENCES dbo.AspNetUsers(Id),
                MatchedUtc datetimeoffset NOT NULL CHECK(DATEPART(TZOFFSET,MatchedUtc)=0),
                UNIQUE(DocumentId,LineNumber),
                FOREIGN KEY(DocumentId,LineNumber) REFERENCES dbo.LedgerEntries(DocumentId,LineNumber)
            );
            """);
        m.Sql("""
            CREATE TRIGGER v3.TR_FinancePeriods_NoOverlap ON v3.FinancePeriods AFTER INSERT,UPDATE
            AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS(SELECT 1 FROM inserted i JOIN v3.FinancePeriods p WITH(UPDLOCK,HOLDLOCK) ON p.Id<>i.Id
                          WHERE p.StartsUtc<i.EndsUtc AND i.StartsUtc<p.EndsUtc)
                    THROW 51286, 'Finance periods cannot overlap.', 1;
                IF EXISTS(SELECT 1 FROM inserted i JOIN deleted old ON old.Id=i.Id
                          WHERE old.StartsUtc<>i.StartsUtc OR old.EndsUtc<>i.EndsUtc OR old.PersianYear<>i.PersianYear OR old.PersianMonth<>i.PersianMonth)
                    THROW 51290, 'An established period boundary cannot be edited.', 1;
            END
            """);
        m.Sql("""
            CREATE TRIGGER v3.TR_FinanceManualItems_Period ON v3.FinanceManualItems AFTER INSERT,UPDATE
            AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS(SELECT 1 FROM inserted i JOIN v3.FinancePeriods p ON p.Id=i.PeriodId
                          WHERE p.Closed=1 OR i.OccurredUtc<p.StartsUtc OR i.OccurredUtc>=p.EndsUtc)
                    THROW 51287, 'Manual item must belong to an open half-open finance period.', 1;
                IF EXISTS(SELECT 1 FROM inserted i JOIN deleted old ON old.Id=i.Id WHERE old.State<>1)
                    THROW 51291, 'An approved or rejected manual item is immutable.', 1;
            END
            """);
        m.Sql("""
            CREATE TRIGGER v3.TR_FinanceLedgerClassifications_Dimension ON v3.FinanceLedgerClassifications AFTER INSERT,UPDATE
            AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS(
                    SELECT 1 FROM inserted i JOIN dbo.LedgerEntries l ON l.DocumentId=i.DocumentId AND l.LineNumber=i.LineNumber
                    JOIN dbo.LedgerDocuments d ON d.Id=l.DocumentId
                    JOIN dbo.LedgerAccounts a ON a.Id=l.AccountId
                    JOIN v3.FinanceCostCenters c ON c.Id=i.CostCenterId
                    LEFT JOIN dbo.Purchases p ON p.Id=d.PurchaseId
                    LEFT JOIN v3.FinanceManualItems m ON m.Id=i.ManualItemId
                    LEFT JOIN v3.FinancePeriods fp ON fp.Id=m.PeriodId
                    WHERE a.Kind<>CASE WHEN i.CategoryKind=1 THEN 6 ELSE 7 END
                    OR (c.BranchId IS NOT NULL AND (COALESCE(a.BranchId,p.BranchId) IS NULL OR c.BranchId<>COALESCE(a.BranchId,p.BranchId)))
                    OR (i.ManualItemId IS NOT NULL AND (m.State<>2 OR m.AmountRial<>l.AmountRial OR m.CategoryId<>i.CategoryId
                       OR m.CostCenterId<>i.CostCenterId OR d.CreatedUtc<fp.StartsUtc OR d.CreatedUtc>=fp.EndsUtc
                       OR l.Side<>CASE WHEN i.CategoryKind=1 THEN 2 ELSE 1 END)))
                    THROW 51288, 'Classification must match the original ledger line, period and financial dimensions.', 1;
            END
            """);
        m.Sql("""
            CREATE TRIGGER v3.TR_FinanceBankMatches_Exact ON v3.FinanceBankMatches AFTER INSERT,UPDATE
            AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS(
                    SELECT 1 FROM inserted i JOIN v3.FinanceBankLines b ON b.Id=i.BankLineId
                    JOIN dbo.LedgerEntries l ON l.DocumentId=i.DocumentId AND l.LineNumber=i.LineNumber
                    JOIN dbo.LedgerAccounts a ON a.Id=l.AccountId
                    WHERE a.Kind<>2 OR b.AmountRialSigned<>CASE WHEN l.Side=1 THEN l.AmountRial ELSE -l.AmountRial END)
                    THROW 51289, 'Bank matching requires the signed amount of an original bank ledger line.', 1;
            END
            """);
        m.Sql("""
            CREATE VIEW v3.FinanceProfitLoss AS
            WITH Amounts AS (
                SELECT p.Id PeriodId,c.CostCenterId,c.CategoryId,CAST(1 AS tinyint) SourceKind,
                       CASE WHEN a.Kind=6 THEN 1 ELSE 2 END CategoryKind,
                       CONVERT(decimal(38,0),CASE WHEN (a.Kind=6 AND l.Side=2) OR (a.Kind=7 AND l.Side=1) THEN l.AmountRial ELSE -l.AmountRial END) AmountRial
                FROM dbo.LedgerEntries l JOIN dbo.LedgerAccounts a ON a.Id=l.AccountId
                JOIN dbo.LedgerDocuments d ON d.Id=l.DocumentId
                JOIN v3.FinancePeriods p ON d.CreatedUtc>=p.StartsUtc AND d.CreatedUtc<p.EndsUtc
                LEFT JOIN v3.FinanceLedgerClassifications c ON c.DocumentId=l.DocumentId AND c.LineNumber=l.LineNumber
                WHERE a.Kind IN(6,7)
                UNION ALL
                SELECT m.PeriodId,m.CostCenterId,m.CategoryId,CAST(2 AS tinyint),m.CategoryKind,CONVERT(decimal(38,0),m.AmountRial)
                FROM v3.FinanceManualItems m WHERE m.State=2 AND NOT EXISTS(SELECT 1 FROM v3.FinanceLedgerClassifications c WHERE c.ManualItemId=m.Id)
            )
            SELECT PeriodId,CostCenterId,CategoryId,SourceKind,
                SUM(CASE WHEN CategoryKind=1 THEN AmountRial ELSE CONVERT(decimal(38,0),0) END) IncomeRial,
                SUM(CASE WHEN CategoryKind=2 THEN AmountRial ELSE CONVERT(decimal(38,0),0) END) ExpenseRial
            FROM Amounts GROUP BY PeriodId,CostCenterId,CategoryId,SourceKind;
            """);
        m.Sql("""
            CREATE VIEW v3.FinanceBankCashFlow AS
                SELECT p.Id PeriodId,
                  SUM(CONVERT(decimal(38,0),CASE WHEN l.Side=1 THEN l.AmountRial ELSE 0 END)) InflowRial,
                  SUM(CONVERT(decimal(38,0),CASE WHEN l.Side=2 THEN l.AmountRial ELSE 0 END)) OutflowRial,
                  SUM(CONVERT(decimal(38,0),CASE WHEN x.BankLineId IS NOT NULL THEN l.AmountRial ELSE 0 END)) MatchedAbsoluteRial
                FROM dbo.LedgerEntries l JOIN dbo.LedgerAccounts a ON a.Id=l.AccountId AND a.Kind=2
                JOIN dbo.LedgerDocuments d ON d.Id=l.DocumentId
                JOIN v3.FinancePeriods p ON d.CreatedUtc>=p.StartsUtc AND d.CreatedUtc<p.EndsUtc
                LEFT JOIN v3.FinanceBankMatches x ON x.DocumentId=l.DocumentId AND x.LineNumber=l.LineNumber
                GROUP BY p.Id;
            """);
        m.Sql("""
            CREATE VIEW v3.FinanceLiabilities AS
                SELECT p.Id PeriodId,a.BranchId,a.Kind AccountKind,
                 SUM(CONVERT(decimal(38,0),CASE WHEN l.Side=2 THEN l.AmountRial ELSE -l.AmountRial END)) BalanceRial
                FROM dbo.LedgerEntries l JOIN dbo.LedgerAccounts a ON a.Id=l.AccountId AND a.Kind IN(3,5,8)
                JOIN dbo.LedgerDocuments d ON d.Id=l.DocumentId
                JOIN v3.FinancePeriods p ON d.CreatedUtc<p.EndsUtc
                GROUP BY p.Id,a.BranchId,a.Kind;
            """);
    }

    protected override void Down(MigrationBuilder m) => m.Sql("""
        DROP VIEW v3.FinanceLiabilities;
        DROP VIEW v3.FinanceBankCashFlow;
        DROP VIEW v3.FinanceProfitLoss;
        DROP TABLE v3.FinanceBankMatches;
        DROP TABLE v3.FinanceBankLines;
        DROP TABLE v3.FinanceLedgerClassifications;
        DROP TABLE v3.FinanceManualItems;
        DROP TABLE v3.FinanceCostCenters;
        DROP TABLE v3.FinanceCategories;
        DROP TABLE v3.FinancePeriods;
        """);
}
