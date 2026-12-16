[CmdletBinding()]
param([Parameter(Mandatory)][ValidatePattern('^Kafe2_(?:Demo|Test_Phase01)_[a-f0-9]{12}$')][string]$Database)
$ErrorActionPreference='Stop'
$q=@'
SET NOCOUNT ON;
;WITH Balances AS (
 SELECT a.Id,a.Kind,COALESCE(SUM(CASE WHEN l.Side=2 THEN CONVERT(decimal(38,0),l.AmountRial) ELSE -CONVERT(decimal(38,0),l.AmountRial) END),0) AS CreditLessDebit
 FROM dbo.LedgerAccounts a LEFT JOIN dbo.LedgerEntries l ON a.Id=l.AccountId GROUP BY a.Id,a.Kind
)
SELECT CONCAT('ledger|',COUNT_BIG(*),'|',SUM(CreditLessDebit),'|',
 SUM(CASE WHEN Kind=3 THEN CreditLessDebit ELSE 0 END),'|',SUM(CASE WHEN Kind=5 THEN CreditLessDebit ELSE 0 END),'|',
 CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT Id,Kind,CreditLessDebit FROM Balances ORDER BY Id FOR JSON PATH)),2)) FROM Balances;
SELECT CONCAT('bookings|',COUNT_BIG(*),'|',SUM(CASE WHEN State IN(1,2) THEN 1 ELSE 0 END),'|',
 CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT Id,BranchId,SeatResourceId,CustomerId,State,StartsUtc,VisitEndsUtc,BlocksUntilUtc
 FROM dbo.Bookings ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES)),2)) FROM dbo.Bookings;
SELECT CONCAT('disputes|',COUNT_BIG(*),'|',SUM(CASE WHEN State=0 THEN 1 ELSE 0 END),'|',
 CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT Id,PurchaseId,InvoiceId,Kind,State,OpenedUtc,ResolvedUtc
 FROM dbo.PurchaseCases WHERE Kind=2 ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES)),2)) FROM dbo.PurchaseCases WHERE Kind=2;
SELECT CONCAT('purchase_snapshots|',COUNT_BIG(*),'|',
 CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT Id,BookingId,CommissionScheduleId,NominalRial,PayableRial,DiscountBasisPoints,PolicySnapshotJson
 FROM dbo.Purchases ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES)),2),'|',
 CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT Id,PurchaseId,UnitRial,Quantity,OptionsSnapshotJson
 FROM dbo.PurchaseLines ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES)),2)) FROM dbo.Purchases;
'@
$output=sqlcmd -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -h -1 -l 8 -Q $q
if($LASTEXITCODE -ne 0){throw 'Isolated SQL fingerprint failed'}
$rows=@($output|Where-Object {$_ -match '^(ledger|bookings|disputes|purchase_snapshots)\|'})
if($rows.Count -ne 4){throw 'Baseline incomplete'}
$bal=$rows[0].Split('|');$bookings=$rows[1].Split('|');$disputes=$rows[2].Split('|')
if([long]$bal[2] -ne 0 -or [long]$bal[3] -le 0 -or [long]$bal[4] -le 0 -or [long]$bookings[2] -lt 1 -or [long]$disputes[2] -lt 1){
 throw 'Baseline must have balanced accounting, nonzero wallet and payable, an open booking and an open dispute'
}
$rows
