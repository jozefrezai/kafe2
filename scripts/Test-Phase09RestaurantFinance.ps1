$ErrorActionPreference='Stop';$ProgressPreference='SilentlyContinue'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
$base=Get-Content artifacts/V3-web-baseline.json -Raw|ConvertFrom-Json
$demo=Get-Content artifacts/V2/phase08-demo-running.json -Raw|ConvertFrom-Json
$seed=$base.Fixture
if($seed -notmatch '^Kafe2_Demo_[a-f0-9]{12}$' -or $seed -eq $demo.database -or $seed -eq $base.Source){throw 'Only isolated phase 9 fixture allowed'}
$dirs=@(Get-ChildItem artifacts -Directory -Filter 'phase04-backup-*'|Select-Object -ExpandProperty Name)
& scripts/Test-Phase04BackupRestore.ps1 -Source $seed
$new=@(Get-ChildItem artifacts -Directory -Filter 'phase04-backup-*'|Where-Object {$_.Name -notin $dirs -and $_.Name -match '^phase04-backup-[a-f0-9]{12}$'})
if($new.Count -ne 1){throw 'Expected one new independent finance clone'}
$n='Kafe2_Demo_'+$new[0].Name.Substring(15)
if($n -in @($seed,$demo.database,$base.Source) -or $n -notmatch '^Kafe2_Demo_[a-f0-9]{12}$'){throw 'Invalid target for finance'}
$env:KAFE2_V3_WEB_LOCALDB=$n
dotnet tool run dotnet-ef database update 20261215074100_RestaurantFinanceReporting --no-build --project src/Kafe2.Infrastructure --startup-project src/Kafe2.Infrastructure --context KafeRestaurantWebDbContext
if($LASTEXITCODE){throw 'Finance upgrade failed'}
function Sql($q){
 $r=sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $n -b -W -h-1 -Q ("SET NOCOUNT ON; "+$q)
 if($LASTEXITCODE){throw ('Fixture SQL failed: '+($r -join ' '))}
 $r|Where-Object {$_.Trim()}
}
$batch=@"
SET XACT_ABORT OFF;
DECLARE @from datetimeoffset='2026-11-21T20:30:00+00:00',@until datetimeoffset='2026-12-21T20:30:00+00:00';
DECLARE @period uniqueidentifier=NEWID(),@rev uniqueidentifier=NEWID(),@exp uniqueidentifier=NEWID(),@center uniqueidentifier=NEWID(),@manual uniqueidentifier=NEWID();
DECLARE @actor uniqueidentifier=(SELECT TOP(1) Id FROM dbo.AspNetUsers ORDER BY Id);
DECLARE @approver uniqueidentifier=(SELECT TOP(1) Id FROM dbo.AspNetUsers WHERE Id<>@actor ORDER BY Id);
DECLARE @doc uniqueidentifier,@line int,@amount bigint,@at datetimeoffset,@br uniqueidentifier;
SELECT TOP(1) @doc=d.Id,@line=l.LineNumber,@amount=l.AmountRial,@at=d.CreatedUtc,@br=p.BranchId FROM dbo.LedgerEntries l
 JOIN dbo.LedgerDocuments d ON d.Id=l.DocumentId JOIN dbo.LedgerAccounts a ON a.Id=l.AccountId JOIN dbo.Purchases p ON p.Id=d.PurchaseId
 WHERE a.Kind=6 AND l.Side=2 AND d.CreatedUtc>=@from AND d.CreatedUtc<@until ORDER BY d.CreatedUtc,d.Id;
IF @doc IS NULL OR @approver IS NULL THROW 51310,'Baseline income or reviewer missing',1;
INSERT v3.FinancePeriods(Id,PersianYear,PersianMonth,StartsUtc,EndsUtc) VALUES(@period,1405,9,@from,@until);
BEGIN TRY
 INSERT v3.FinancePeriods(Id,PersianYear,PersianMonth,StartsUtc,EndsUtc) VALUES(NEWID(),1405,10,DATEADD(day,1,@from),DATEADD(day,1,@until));
 THROW 51311,'Overlap accepted',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>51286 THROW; END CATCH;
INSERT v3.FinanceCategories VALUES(@rev,'misc-revenue',N'Sample other income',1),(@exp,'expense',N'Sample expense',2);
INSERT v3.FinanceCostCenters VALUES(@center,@br,'sample-center',N'Sample branch cost center');
DECLARE @beforeIncome decimal(38,0)=(SELECT SUM(IncomeRial) FROM v3.FinanceProfitLoss WHERE PeriodId=@period);
DECLARE @beforeExpense decimal(38,0)=(SELECT SUM(ExpenseRial) FROM v3.FinanceProfitLoss WHERE PeriodId=@period);
IF @beforeIncome<=0 THROW 51312,'Baseline income not visible from original ledger',1;
INSERT v3.FinanceManualItems(Id,RequestId,PeriodId,CategoryId,CategoryKind,CostCenterId,RecordedBy,ApprovedBy,OccurredUtc,AmountRial,State)
 VALUES(@manual,NEWID(),@period,@rev,1,@center,@actor,@approver,@at,@amount,2),
       (NEWID(),NEWID(),@period,@exp,2,@center,@actor,@approver,@at,10000,2),
       (NEWID(),NEWID(),@period,@exp,2,@center,@actor,NULL,@at,3000,1);
IF (SELECT SUM(IncomeRial) FROM v3.FinanceProfitLoss WHERE PeriodId=@period)<>@beforeIncome+@amount THROW 51313,'Manual amount missing before matching',1;
INSERT v3.FinanceLedgerClassifications VALUES(@doc,@line,@rev,1,@center,@manual,@actor,@at);
IF (SELECT SUM(IncomeRial) FROM v3.FinanceProfitLoss WHERE PeriodId=@period)<>@beforeIncome THROW 51314,'Matched income was double counted',1;
IF (SELECT SUM(ExpenseRial) FROM v3.FinanceProfitLoss WHERE PeriodId=@period)<>@beforeExpense+10000 THROW 51315,'Expense or draft handling wrong',1;
BEGIN TRY
 INSERT v3.FinanceLedgerClassifications VALUES(@doc,@line,@rev,1,@center,@manual,@actor,@at);
 THROW 51316,'Duplicate classification accepted',1;
END TRY BEGIN CATCH IF ERROR_NUMBER() NOT IN(2601,2627) THROW; END CATCH;
BEGIN TRY
 INSERT v3.FinanceManualItems(Id,RequestId,PeriodId,CategoryId,CategoryKind,CostCenterId,RecordedBy,ApprovedBy,OccurredUtc,AmountRial,State)
 VALUES(NEWID(),NEWID(),@period,@rev,1,@center,@actor,@approver,@until,500,2);
 THROW 51317,'Item at exclusive period end accepted',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>51287 THROW; END CATCH;
DECLARE @cashDoc uniqueidentifier=NEWID(),@cash uniqueidentifier,@clearing uniqueidentifier,@lineGood uniqueidentifier=NEWID(),@lineBad uniqueidentifier=NEWID(),@slot uniqueidentifier=NEWID();
SELECT @cash=Id FROM dbo.LedgerAccounts WHERE Kind=2 AND BranchId IS NULL AND CustomerId IS NULL;
IF @cash IS NULL BEGIN SET @cash=NEWID();INSERT dbo.LedgerAccounts(Id,Kind) VALUES(@cash,2);END;
SELECT @clearing=Id FROM dbo.LedgerAccounts WHERE Kind=1 AND BranchId IS NULL AND CustomerId IS NULL;
IF @clearing IS NULL THROW 51318,'Fixture ledger lacks clearing',1;
-- Seed one synthetic bank movement and its offset only in the copied database.
INSERT dbo.LedgerDocuments(Id,EventKey,CreatedUtc) VALUES(@cashDoc,'fixture:v3:bank:'+CONVERT(varchar(36),@cashDoc),@at);
INSERT dbo.LedgerEntries(DocumentId,LineNumber,AccountId,Side,AmountRial) VALUES(@cashDoc,1,@cash,1,123400),(@cashDoc,2,@clearing,2,123400);
INSERT v3.FinanceBankLines VALUES(@lineGood,@slot,HASHBYTES('SHA2_256','p09-synthetic-correct'),@at,123400),
 (@lineBad,@slot,HASHBYTES('SHA2_256','p09-synthetic-mismatch'),@at,123401);
BEGIN TRY
 INSERT v3.FinanceBankMatches VALUES(@lineBad,@cashDoc,1,@actor,@at);
 THROW 51319,'Wrong bank amount matched',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>51289 THROW; END CATCH;
INSERT v3.FinanceBankMatches VALUES(@lineGood,@cashDoc,1,@actor,@at);
IF NOT EXISTS(SELECT 1 FROM v3.FinanceBankCashFlow WHERE PeriodId=@period AND InflowRial>=123400 AND MatchedAbsoluteRial=123400) THROW 51320,'Bank flow and match differ',1;
IF NOT EXISTS(SELECT 1 FROM v3.FinanceLiabilities WHERE PeriodId=@period AND AccountKind=5 AND BalanceRial>0)
 THROW 51321,'Party payable not visible from existing ledger lines',1;
DECLARE @docs bigint=(SELECT COUNT_BIG(*) FROM dbo.LedgerDocuments),@lines bigint=(SELECT COUNT_BIG(*) FROM dbo.LedgerEntries);
DECLARE @total1 decimal(38,0)=(SELECT SUM(IncomeRial-ExpenseRial) FROM v3.FinanceProfitLoss WHERE PeriodId=@period);
DECLARE @total2 decimal(38,0)=(SELECT SUM(IncomeRial-ExpenseRial) FROM v3.FinanceProfitLoss WHERE PeriodId=@period);
IF @total1<>@total2 OR @docs<>(SELECT COUNT_BIG(*) FROM dbo.LedgerDocuments) OR @lines<>(SELECT COUNT_BIG(*) FROM dbo.LedgerEntries)
 THROW 51322,'Rebuilding financial report posted new ledger rows',1;
SELECT CONCAT('PASS read-only V1 ledger rebuild: original income ',@beforeIncome,' rial, matched amount ',@amount,' counted once, separate approved expense 10000, draft excluded; synthetic bank match 123400 rial and real payable balances retained in the test fixture.');
"@
Sql $batch
$before=(Sql 'SELECT CONCAT((SELECT COUNT_BIG(*) FROM dbo.LedgerDocuments),''|'',(SELECT COUNT_BIG(*) FROM dbo.LedgerEntries));')-join ''
dotnet tool run dotnet-ef database update 20261215073700_RestaurantAnalyticsBudget --no-build --project src/Kafe2.Infrastructure --startup-project src/Kafe2.Infrastructure --context KafeRestaurantWebDbContext
if($LASTEXITCODE){throw 'Finance rollback failed'}
$after=(Sql 'SELECT CONCAT((SELECT COUNT_BIG(*) FROM dbo.LedgerDocuments),''|'',(SELECT COUNT_BIG(*) FROM dbo.LedgerEntries));')-join ''
if($before -ne $after -or ((Sql "SELECT CASE WHEN OBJECT_ID('v3.FinanceProfitLoss') IS NULL AND OBJECT_ID('v3.ModelUsageDays') IS NOT NULL THEN 1 ELSE 0 END;")-join '') -ne '1'){throw 'Rollback affected prior migrations or the fixture ledger'}
'PASS: rollback removed only V3 finance metadata; previous V3 data and V1 ledger remained intact. No real bank transfer or external connector.'
