param([Parameter(Mandatory)][ValidatePattern('^Kafe2_(?:Demo|Test_Phase01)_[a-f0-9]{12}$')][string]$Source)
$ErrorActionPreference='Stop'
$root=(Split-Path -Parent $PSScriptRoot)
Set-Location -LiteralPath $root
& ./scripts/Confirm-PhaseGate.ps1 -Phase 3
$suffix=[guid]::NewGuid().ToString('N').Substring(0,12)
$target="Kafe2_Demo_$suffix"
if($Source -eq $target){throw 'Restore target must be separate.'}
$dir=Join-Path $root "artifacts/phase04-backup-$suffix"
[void](New-Item -ItemType Directory -Path $dir)
$bak=(Join-Path $dir 'synthetic.bak').Replace("'","''")
$mdf=(Join-Path $dir 'restored.mdf').Replace("'","''")
$ldf=(Join-Path $dir 'restored_log.ldf').Replace("'","''")
function Query([string]$db,[string]$sql){
    if($db -notin @($Source,$target,'master')){throw 'Wrong LocalDB database.'}
    $r=& sqlcmd -S '(localdb)\MSSQLLocalDB' -E -d $db -l 8 -b -W -h -1 -Q ("SET NOCOUNT ON; "+$sql)
    if($LASTEXITCODE){throw "Isolated SQL operation failed ($LASTEXITCODE): $r"}
    @($r|Where-Object {$_ -ne ''})
}
$files=Query $Source "SELECT (type_desc COLLATE DATABASE_DEFAULT)+':'+(name COLLATE DATABASE_DEFAULT) FROM sys.database_files ORDER BY file_id;"
if($files.Count -ne 2){throw 'Expected two files in a disposable synthetic database.'}
$data=($files|Where-Object {$_ -like 'ROWS:*'}).Substring(5)
$log=($files|Where-Object {$_ -like 'LOG:*'}).Substring(4)
if(!$data -or !$log -or $data -notmatch '^[A-Za-z0-9_]+$' -or $log -notmatch '^[A-Za-z0-9_]+$'){throw 'Unexpected file layout.'}
$signature=@'
;WITH Balances AS (
 SELECT a.Id,a.Kind,SUM(CASE WHEN e.Side=1 THEN CONVERT(bigint,e.AmountRial) WHEN e.Side=2 THEN -CONVERT(bigint,e.AmountRial) ELSE 0 END) AS Balance
 FROM LedgerAccounts a LEFT JOIN LedgerEntries e ON a.Id=e.AccountId GROUP BY a.Id,a.Kind
)
SELECT CONCAT(
 (SELECT COUNT(*) FROM Bookings),'|',(SELECT COUNT(*) FROM Purchases),'|',
 (SELECT COUNT(*) FROM LedgerDocuments),'|',(SELECT COUNT(*) FROM LedgerEntries),'|',
 (SELECT COUNT(*) FROM SettlementRequests),'|',COALESCE(SUM(Balance),0),'|',
 COALESCE(SUM(CASE WHEN Kind=3 THEN Balance ELSE 0 END),0),'|',
 COALESCE(CONVERT(varchar(64),HASHBYTES('SHA2_256',
   STRING_AGG(CONVERT(nvarchar(max),CONCAT(CONVERT(varchar(36),Id),':',Kind,':',Balance)),N',') WITHIN GROUP (ORDER BY Id)),2),'empty'))
FROM Balances;
'@
$before=[string]((Query $Source $signature) -join '')
$n=$before -split '\|'
if($n.Count -ne 8 -or [int]$n[2] -lt 1 -or [int]$n[3] -lt 2 -or [long]$n[5] -ne 0){throw 'A populated balanced synthetic ledger is required.'}
if((Query master "SELECT CASE WHEN DB_ID(N'$target') IS NULL THEN 0 ELSE 1 END;") -ne '0'){throw 'Restore target already exists.'}
[void](Query master "BACKUP DATABASE [$Source] TO DISK=N'$bak' WITH COPY_ONLY,CHECKSUM; RESTORE VERIFYONLY FROM DISK=N'$bak' WITH CHECKSUM;")
$sw=[Diagnostics.Stopwatch]::StartNew()
[void](Query master "RESTORE DATABASE [$target] FROM DISK=N'$bak' WITH MOVE N'$data' TO N'$mdf', MOVE N'$log' TO N'$ldf', CHECKSUM,RECOVERY;")
$sw.Stop()
$after=[string]((Query $target $signature) -join '')
$again=[string]((Query $Source $signature) -join '')
if($before -ne $after -or $before -ne $again){throw 'Source/restore mismatch or concurrent state change.'}
"PASS: synthetic LocalDB backup verified and restored to a separate database in $([math]::Round($sw.Elapsed.TotalMilliseconds,1))ms."
"Bookings=$($n[0]); purchases=$($n[1]); documents=$($n[2]); lines=$($n[3]); settlements=$($n[4]); trial balance=$($n[5]) Rial; wallet net debit minus credit=$($n[6]) Rial; all per-account balances matched."
"No external data, no production SQL or publication; backup and restored files remain under the excluded local artifacts directory."
