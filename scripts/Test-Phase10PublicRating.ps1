$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
$baseline=Get-Content artifacts/V3-web-baseline.json -Raw | ConvertFrom-Json
if($baseline.Fixture -notmatch '^Kafe2_Demo_[a-f0-9]{12}$' -or $baseline.Fixture -eq $baseline.Source){throw 'Expected isolated synthetic fixture'}
$before=@(Get-ChildItem artifacts -Directory -Filter 'phase04-backup-*' | ForEach-Object Name)
& ./scripts/Test-Phase04BackupRestore.ps1 -Source $baseline.Fixture
$new=@(Get-ChildItem artifacts -Directory -Filter 'phase04-backup-*' | Where-Object Name -NotIn $before)
if($new.Count -ne 1 -or $new[0].Name -notmatch '^phase04-backup-([a-f0-9]{12})'){throw 'Could not identify clone'}
$clone='Kafe2_Demo_'+$Matches[1]
if($clone -in @($baseline.Fixture,$baseline.Source)){throw 'Invalid clone'}
function Sql([string]$statement){
  $result=& sqlcmd -S '(localdb)\MSSQLLocalDB' -E -d $clone -l 8 -b -W -h -1 -Q ("SET NOCOUNT ON; SET QUOTED_IDENTIFIER ON; SET ANSI_NULLS ON; SET ANSI_PADDING ON; SET ANSI_WARNINGS ON; SET ARITHABORT ON; SET CONCAT_NULL_YIELDS_NULL ON; SET NUMERIC_ROUNDABORT OFF; "+$statement)
  if($LASTEXITCODE){throw ('Isolated LocalDB command failed: '+($result -join ' '))}
  @($result | Where-Object {$_})
}
$branch=(Sql 'SELECT TOP(1) br.Id FROM dbo.Branches br WHERE br.BusinessReview=1 AND br.OwnerAcceptance=1 AND br.MapReview=1 AND br.Latitude IS NOT NULL AND br.Longitude IS NOT NULL AND EXISTS(SELECT 1 FROM dbo.Bookings b WHERE b.BranchId=br.Id) AND NOT EXISTS(SELECT 1 FROM dbo.Bookings b JOIN dbo.Visits v ON v.BookingId=b.Id JOIN dbo.VisitRatings r ON r.VisitId=v.Id WHERE b.BranchId=br.Id) ORDER BY br.Id;' | Select-Object -First 1)
if($branch -notmatch '^[0-9a-fA-F-]{36}$' -or !($branch -as [Guid])){throw 'No suitable synthetic branch'}
$port=5193
if(Get-NetTCPConnection -State Listen -LocalPort $port -ErrorAction SilentlyContinue){throw 'Test port is in use'}
$app=(Resolve-Path artifacts/phase10-v1-rating/app).Path
$env:KAFE2_WEB_SANDBOX=$clone
$env:KAFE2_WEB_PREVIEW_PORT=[string]$port
$appProcess=Start-Process dotnet -ArgumentList 'Kafe2.Web.dll' -WorkingDirectory $app -WindowStyle Hidden -RedirectStandardOutput (Join-Path $app 'probe.stdout') -RedirectStandardError (Join-Path $app 'probe.stderr') -PassThru
$handler=[System.Net.Http.HttpClientHandler]::new()
$handler.UseProxy=$false
$handler.UseCookies=$false
$handler.AllowAutoRedirect=$false
$client=[System.Net.Http.HttpClient]::new($handler)
$client.Timeout=[TimeSpan]::FromSeconds(5)
function Http([string]$relative,[string]$method='GET'){
    $request=[System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::new($method),("http://127.0.0.1:${port}/api/v1"+$relative))
    [void]$request.Headers.TryAddWithoutValidation('Accept','application/json, application/problem+json')
    try{
       $res=$client.SendAsync($request).GetAwaiter().GetResult()
       try{
          $headers=@{}
          foreach($header in $res.Headers){$headers[$header.Key]=@($header.Value)}
          @{StatusCode=[int]$res.StatusCode;Content=$res.Content.ReadAsStringAsync().GetAwaiter().GetResult();Headers=$headers}
       }finally{$res.Dispose()}
    }finally{$request.Dispose()}
}
function Check([bool]$truth,[string]$name){if(!$truth){throw $name};"PASS: $name"}
try{
    for($i=0;$i -lt 30;$i++){try{if((Http '/cities').StatusCode -eq 200){break}}catch{};if($appProcess.HasExited -or $i -eq 29){throw 'Web app not available'};Start-Sleep -Milliseconds 250}
    $url="/branches/$branch/rating"
    $empty=Http $url
    $row=$empty.Content | ConvertFrom-Json -AsHashtable
    Check ($empty.StatusCode -eq 200 -and $row.PSBase.Count -eq 3 -and $row['branchId'] -eq $branch -and $row['count'] -eq 0 -and $null -eq $row['average']) 'No ratings is zero and null average, never a fake star score'
    [void](Sql "DECLARE @bid uniqueidentifier='$branch',@bk uniqueidentifier,@user uniqueidentifier,@v uniqueidentifier,@c uniqueidentifier; SELECT TOP(1) @bk=Id,@user=CustomerId FROM dbo.Bookings WHERE BranchId=@bid ORDER BY Id; SELECT TOP(1) @v=Id FROM dbo.Visits WHERE BookingId=@bk ORDER BY Id; IF @v IS NULL BEGIN SET @v=NEWID(); SET @c=NEWID(); INSERT dbo.EntryCredentials(Id,BookingId,Kind,SecretDigest,ExpiresUtc) VALUES(@c,@bk,2,N'inert-fixture-proof',SYSDATETIMEOFFSET()); INSERT dbo.Visits(Id,BookingId,EntryCredentialId,ArrivedUtc) VALUES(@v,@bk,@c,SYSDATETIMEOFFSET()); END; INSERT dbo.VisitRatings(Id,VisitId,SubmittedById,Stars,ManagerOnlyComment) VALUES(NEWID(),@v,@user,4,N'internal-only synthetic review');")
    $positive=Http $url
    $row=$positive.Content | ConvertFrom-Json -AsHashtable
    Check ($positive.StatusCode -eq 200 -and $row.PSBase.Count -eq 3 -and $row['count'] -eq 1 -and $row['average'] -eq 4 -and $positive.Content -notlike '*internal-only*') 'Actual recorded rating is aggregated without review text, per-review IDs or customer data'
    Check ($positive.Headers['Cache-Control'] -contains 'no-store' -and !$positive.Headers.ContainsKey('Set-Cookie')) 'Rating is read-only, uncached and sessionless'
    $bad=Http '/branches/invalid/rating'
    $unexpected=Http ($url+'?include=private')
    $invalidCode=($unexpected.Content | ConvertFrom-Json).code
    if($bad.StatusCode -ne 400 -or $unexpected.StatusCode -ne 400 -or $invalidCode -ne 'invalid_request'){throw "invalid path status=$($bad.StatusCode); query status=$($unexpected.StatusCode); problem code=$invalidCode"}
    'PASS: Invalid branch identifier and extra query are rejected'
    $missing=Http ('/branches/'+[guid]::NewGuid().ToString('D')+'/rating')
    Check ($missing.StatusCode -eq 404 -and ($missing.Content | ConvertFrom-Json).code -eq 'not_found') 'Unknown branch is not found'
    [void](Sql "UPDATE dbo.Branches SET BusinessReview=0 WHERE Id='$branch';")
    $hidden=Http $url
    Check ($hidden.StatusCode -eq 404 -and $hidden.Content -notlike '*internal-only*') 'Unpublished branch no longer exposes even its aggregate'
    Check ((Http '/ratings' 'POST').StatusCode -eq 404) 'Unverified versioned ratings write route remains unmounted'
}finally{$client.Dispose();if(!$appProcess.HasExited){Stop-Process -Id $appProcess.Id}}
