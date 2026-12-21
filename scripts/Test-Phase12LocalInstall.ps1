[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
& ./scripts/Confirm-PhaseGate.ps1 -Phase 11
$base=Get-Content artifacts/V3-web-baseline.json -Raw|ConvertFrom-Json
$preview=Get-Content artifacts/V2/phase08-demo-running.json -Raw|ConvertFrom-Json
$source=[string]$base.Source
if($source -cnotmatch '^Kafe2_Demo_[a-f0-9]{12}$' -or $source -in @($base.Fixture,$preview.database)){throw 'Only the known populated V2 acceptance source is allowed.'}
$tag=[guid]::NewGuid().ToString('N').Substring(0,12)
$copy='Kafe2_Demo_'+$tag
$fresh='Kafe2_Demo_'+[guid]::NewGuid().ToString('N').Substring(0,12)
if($fresh -in @($copy,$source,$base.Fixture,$preview.database) -or $copy -in @($source,$base.Fixture,$preview.database)){throw 'Synthetic database targets must be independent.'}
$out=Join-Path 'artifacts' ('phase12-install-'+$tag)
[void](New-Item $out -ItemType Directory)
$restore=(Get-Content scripts/Test-Phase04BackupRestore.ps1 -Raw).Replace('$root=(Split-Path -Parent $PSScriptRoot)','$root=(Get-Location).Path').Replace('$suffix=[guid]::NewGuid().ToString(''N'').Substring(0,12)',('$suffix='''+$tag+''''))
& ([scriptblock]::Create($restore)) -Source $source *> "$out/restore.log"
if(!(Get-Content "$out/restore.log" -Raw).Contains('synthetic LocalDB backup verified and restored to a separate database')){throw 'Synthetic backup was not verified.'}
function Query([string]$db,[string]$q){
    if($db -notin @('master',$source,$copy,$fresh)){throw 'Unexpected database target.'}
    $r=& sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $db -l 8 -b -W -h-1 -Q ("SET NOCOUNT ON; "+$q)
    if($LASTEXITCODE -ne 0){throw 'Isolated SQL assertion failed.'}
    ($r -join '').Trim()
}
if((Query 'master' "SELECT CASE WHEN DB_ID('$fresh') IS NULL THEN 1 ELSE 0 END;") -ne '1'){throw 'Fresh target was not empty.'}
$contexts=@('KafeDbContext','KafeGrowthDbContext','KafeRestaurantWebDbContext')
$keys=@('KAFE2_DESIGN_SQL','KAFE2_V2_LOCALDB','KAFE2_V3_WEB_LOCALDB')
$previous=@{}
foreach($key in $keys){$previous[$key]=[Environment]::GetEnvironmentVariable($key,'Process')}
function Migrate([string]$db,[string]$context,[string]$target){
    if($db -notin @($fresh,$copy) -or $context -notin $contexts){throw 'Updates are restricted to the two new synthetic targets.'}
    $env:KAFE2_DESIGN_SQL="Server=(localdb)\MSSQLLocalDB;Database=$db;Integrated Security=true;TrustServerCertificate=true;Connect Timeout=10"
    $env:KAFE2_V2_LOCALDB=$db
    $env:KAFE2_V3_WEB_LOCALDB=$db
    $argv=@('database','update')
    if($target){$argv+=$target}
    $argv+=@('--no-build','--project','src/Kafe2.Infrastructure','--startup-project','src/Kafe2.Infrastructure','--context',$context)
    & dotnet tool run dotnet-ef @argv *>> "$out/$context.log"
    if($LASTEXITCODE){throw "Migration failed on $context. Details in the isolated local evidence."}
}
$domain=@(
    'dbo.Purchases~Id','dbo.Bookings~Id','dbo.PurchaseInvoices~Id','dbo.LedgerDocuments~Id',
    'dbo.LedgerEntries~DocumentId,LineNumber','v2.GiftCredits~Id','v2.CouponCampaigns~Id','v2.MarketerRewardEvents~Id'
)
$expressions=foreach($spec in $domain){
    $table,$order=$spec.Split('~')
    "CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM $table ORDER BY $order FOR JSON PATH,INCLUDE_NULL_VALUES)),2)"
}
$sig="SELECT CONCAT_WS('|',"+($expressions -join ',')+");"
$hist=@('dbo.__EFMigrationsHistory','v2.__GrowthMigrationsHistory','dbo.__KafeV3WebMigrationsHistory')
$versions="SELECT CONCAT_WS('|',"+(($hist|ForEach-Object {"(SELECT STRING_AGG(MigrationId,',') WITHIN GROUP (ORDER BY MigrationId) FROM $_)"}) -join ',')+");"
try {
    foreach($context in $contexts){Migrate $fresh $context}
    $installed=Query $fresh $versions
    if($installed.Split('|').Length -ne 3 -or !$installed.Contains('OperationalModelRoutes')){throw 'Missing the latest version history.'}
    if((Query $fresh "SELECT CONCAT((SELECT COUNT(*) FROM dbo.Purchases),'|',(SELECT COUNT(*) FROM dbo.LedgerDocuments),'|',(SELECT COUNT(*) FROM v2.FeatureActivations WHERE Enabled=1));") -ne '0|0|0'){throw 'A clean installation must not initialize trading or enabled growth flags.'}
    'PASS Phase 12: clean V1, V2, V3 web installation through current migrations; no trading data and no enabled growth flags.'
    $baseline=Query $source $sig
    if($baseline.Split('|').Length -ne 8 -or (Query $copy $sig) -cne $baseline){throw 'V2 source and copied data differ.'}
    foreach($context in $contexts){Migrate $copy $context}
    if((Query $copy $versions) -cne $installed -or (Query $copy $sig) -cne $baseline){throw 'Populated upgrade differs from the fresh schema or altered older financial data.'}
    'PASS Phase 12: populated V2 copy upgrades through current V3; schema history agrees with the fresh install and eight data fingerprints match.'
    Migrate $copy 'KafeRestaurantWebDbContext' '0'
    if((Query $copy "SELECT CASE WHEN OBJECT_ID('v3.RestaurantHalls','U') IS NULL THEN 1 ELSE 0 END;") -ne '1' -or (Query $copy $sig) -cne $baseline){throw 'V3 rollback failed or changed older data.'}
    Migrate $copy 'KafeRestaurantWebDbContext'
    if((Query $copy $versions) -cne $installed -or (Query $copy $sig) -cne $baseline -or (Query $source $sig) -cne $baseline){throw 'Reapplication changed original data or migration history.'}
    'PASS Phase 12: V3 rollback and reapplication on the disposable copy preserve all eight fingerprints; source remains unchanged.'
} finally {foreach($key in $keys){[Environment]::SetEnvironmentVariable($key,$previous[$key],'Process')}}

