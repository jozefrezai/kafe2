[CmdletBinding()]
param([switch]$VerifyRollback)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
if (!(Test-Path -LiteralPath 'Kafe2.sln' -PathType Leaf)) { throw 'Open the KAFE2 solution root.' }
$oldTest = $env:KAFE2_TEST_DATABASE
$oldDesign = $env:KAFE2_DESIGN_SQL
$instance = '(localdb)\MSSQLLocalDB'
$testName = 'Kafe2_Test_Phase01_' + [Guid]::NewGuid().ToString('N').Substring(0,12)
function RunDotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet command failed (exit $LASTEXITCODE)." }
}
function Invoke-TestSql([string] $Database, [string] $Sql) {
    if ($Database -ne 'master' -and $Database -ne $testName) { throw 'Invalid test SQL target.' }
    & sqlcmd -I -S $instance -E -d $Database -b -l 10 -h -1 -W -Q ("SET NOCOUNT ON; SET XACT_ABORT ON; " + $Sql)
    if ($LASTEXITCODE -ne 0) { throw "SQL verification failed (exit $LASTEXITCODE)." }
}
function Update-TestSchema([string] $Migration) {
    $parameters = @('tool','run','dotnet-ef','database','update')
    if ($Migration) { $parameters += $Migration }
    $parameters += @('--project','src/Kafe2.Infrastructure','--startup-project','src/Kafe2.Infrastructure','--context','KafeDbContext')
    RunDotnet @parameters
}
try {
    if ([int]((Invoke-TestSql 'master' "SELECT CASE WHEN DB_ID('$testName') IS NULL THEN 0 ELSE 1 END;") -join '') -ne 0) {
        throw 'Database is not fresh. No migration was started.'
    }
    $env:KAFE2_TEST_DATABASE = $testName
    $env:KAFE2_DESIGN_SQL = "Server=$instance;Database=$testName;Integrated Security=true;TrustServerCertificate=true;Connect Timeout=10"
    "Test database: $testName"
    Update-TestSchema 'InitialV1'
    Invoke-TestSql $testName @'
BEGIN TRAN;
INSERT dbo.LedgerAccounts(Id,Kind) VALUES ('6D75929D-CF6F-4B48-B5B2-7DC0362C190A',6),('24BFE72A-2B77-4533-B8B1-039632E10B57',7);
INSERT dbo.LedgerDocuments(Id,EventKey,CreatedUtc) VALUES ('DB59E11D-F520-4D24-9C68-4A0C8E717162','test:prior-ledger','2026-12-14T05:00:00+00:00');
INSERT dbo.LedgerEntries(DocumentId,LineNumber,AccountId,Side,AmountRial) VALUES
 ('DB59E11D-F520-4D24-9C68-4A0C8E717162',1,'6D75929D-CF6F-4B48-B5B2-7DC0362C190A',1,1234),
 ('DB59E11D-F520-4D24-9C68-4A0C8E717162',2,'24BFE72A-2B77-4533-B8B1-039632E10B57',2,1234);
COMMIT;
'@
    $verify = @'
IF NOT EXISTS(SELECT 1 FROM dbo.LedgerDocuments WHERE Id='DB59E11D-F520-4D24-9C68-4A0C8E717162' AND EventKey='test:prior-ledger')
  THROW 51058,'Old journal header not preserved',1;
IF (SELECT COUNT(*) FROM dbo.LedgerEntries WHERE DocumentId='DB59E11D-F520-4D24-9C68-4A0C8E717162') <> 2
  THROW 51059,'Old journal row count changed',1;
IF (SELECT SUM(CAST(AmountRial AS decimal(38,0))) FROM dbo.LedgerEntries WHERE DocumentId='DB59E11D-F520-4D24-9C68-4A0C8E717162' AND Side=1) <> 1234
  OR (SELECT SUM(CAST(AmountRial AS decimal(38,0))) FROM dbo.LedgerEntries WHERE DocumentId='DB59E11D-F520-4D24-9C68-4A0C8E717162' AND Side=2) <> 1234
  THROW 51060,'Old journal balance changed',1;
SELECT 'Upgrade/reapply preserved old journal: two lines, debit and credit 1234';
'@
    Update-TestSchema ''
    Invoke-TestSql $testName $verify
    Update-TestSchema ''
    Invoke-TestSql $testName $verify
    RunDotnet build Kafe2.sln -c Release

    if ($VerifyRollback) {
        Update-TestSchema 'InitialV1'
        Invoke-TestSql $testName $verify
        Invoke-TestSql $testName "IF OBJECT_ID('dbo.TR_LedgerDocuments_AppendOnly','TR') IS NOT NULL OR OBJECT_ID('dbo.TR_LedgerEntries_AppendOnly','TR') IS NOT NULL THROW 51061,'Rollback left history triggers',1; SELECT 'Rollback of protection migration verified';"
        Update-TestSchema ''
        Invoke-TestSql $testName $verify
    }
    RunDotnet test Kafe2.sln -c Release --no-build
} finally {
   $env:KAFE2_TEST_DATABASE = $oldTest
   $env:KAFE2_DESIGN_SQL = $oldDesign
}



