param([Parameter(Mandatory)][ValidatePattern('^Kafe2_Demo_[a-f0-9]{12}$')][string]$Source)
$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
$base='http://127.0.0.1:5202'
$port=5202
if(Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue){throw 'Dedicated test port occupied'}
$path="artifacts/V2-maintenance/$Source/last-verified.json"
$m=Get-Content -LiteralPath $path -Raw|ConvertFrom-Json
if($m.BackupDigest -notmatch '^[a-f0-9]{64}$'){throw 'Invalid backup marker'}
$at=([datetimeoffset]$m.VerifiedUtc).UtcDateTime
$candidates=@(Get-ChildItem artifacts -Directory -Filter 'phase04-backup-*'|Where-Object {$_.Name -match '^phase04-backup-[a-f0-9]{12}$' -and [math]::Abs(($_.LastWriteTimeUtc-$at).TotalMinutes) -lt 6})
$matched=@($candidates|Where-Object {
 $file=Join-Path $_.FullName 'synthetic.bak'
 (Test-Path -LiteralPath $file) -and (Get-FileHash -LiteralPath $file).Hash -eq $m.BackupDigest
})
if($matched.Count -ne 1){throw 'Expected exactly one verified backup artifact'}
$name='Kafe2_Demo_'+$matched[0].Name.Substring(15)
if($name -eq $Source -or $name -notmatch '^Kafe2_Demo_[a-f0-9]{12}$'){throw 'Target is not the independent restore'}
function Fingerprint($n){
 if($n -notin @($Source,$name)){throw 'Invalid synthetic database source'}
 $q=@"
SET NOCOUNT ON;
SELECT CONCAT((SELECT COUNT_BIG(*) FROM dbo.Purchases),'|',(SELECT COUNT_BIG(*) FROM dbo.LedgerDocuments),'|',
 (SELECT COUNT_BIG(*) FROM dbo.LedgerEntries),'|',(SELECT COUNT_BIG(*) FROM v2.MarketerRewardEvents),'|',
 (SELECT COALESCE(SUM(GrantedRial),0) FROM v2.MarketerRewardEvents),'|',
 (SELECT COUNT_BIG(*) FROM v2.AdvertisingEvents WHERE BillableRial>0),'|',(SELECT COALESCE(SUM(BillableRial),0) FROM v2.AdvertisingEvents));
"@
 $r=sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $n -b -W -h-1 -Q $q
 if($LASTEXITCODE){throw 'Synthetic restored financial signature unavailable'}
 ($r -join '').Trim()
}
$prior=Fingerprint $name
if($prior -ne (Fingerprint $Source)){throw 'Restore does not match the source snapshot'}
$s=[Diagnostics.ProcessStartInfo]::new((Get-Command dotnet -CommandType Application).Source,'Kafe2.Web.dll')
$s.WorkingDirectory=(Resolve-Path 'artifacts/V2/web').Path;$s.UseShellExecute=$false;$s.CreateNoWindow=$true
foreach($k in @($s.EnvironmentVariables.Keys)){if($k -match '^(KAFE2_|ConnectionStrings__|ASPNETCORE_|DOTNET_)'){$s.EnvironmentVariables.Remove([string]$k)}}
$s.EnvironmentVariables['KAFE2_WEB_SANDBOX']=$name;$s.EnvironmentVariables['KAFE2_WEB_PREVIEW_PORT']='5202';$s.EnvironmentVariables['KAFE2_WEB_GROWTH_PREVIEW']='isolated';$s.EnvironmentVariables['Logging__LogLevel__Microsoft']='Warning'
$proc=[Diagnostics.Process]::Start($s)
try{
 $listener=$null
 for($i=0;$i -lt 30;$i++){if($proc.HasExited){throw 'Release failed'};$listener=Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue|Where-Object {$_.LocalAddress -eq '127.0.0.1' -and $_.OwningProcess -eq $proc.Id};if($listener){break};Start-Sleep -Milliseconds 250}
 if(!$listener){throw 'Release not bound to loopback'}
 foreach($url in '/','/ops.html','/growth-v2.html','/growth-v2.js','/growth-v2.css'){
   $r=Invoke-WebRequest -Uri ($base+$url) -TimeoutSec 10
   if($r.StatusCode -ne 200){throw 'Release on restored copy could not serve application'}
 }
 $cities=(Invoke-RestMethod "$base/api/v1/cities").items
 if(@($cities).Count -ne 2){throw 'Restored cities not visible'}
 foreach($city in $cities){
  $items=(Invoke-RestMethod "$base/api/v1/search?cityId=$($city.id)").items
  if(@($items).Count -ne 1){throw 'Restored offer not visible in each city'}
 }
 $isPrivate=Invoke-WebRequest -Uri "$base/api/discovery/ops/growth-v2/backup-health" -SkipHttpErrorCheck -TimeoutSec 10
 if($isPrivate.StatusCode -ne 401){throw 'Private restored report was exposed'}
 if((Fingerprint $name) -ne $prior -or (Fingerprint $Source) -ne $prior){throw 'Release startup changed snapshot'}
 'PASS: canonical V2 package starts with its actual independently restored populated backup; home and panels loaded, two separate city catalogues retained, unauthorized backup read denied, and financial signatures of the source and restore unchanged.'
}finally{if(!$proc.HasExited){$proc.Kill();$proc.WaitForExit()};$proc.Dispose()}
