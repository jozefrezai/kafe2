[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
& ./scripts/Confirm-PhaseGate.ps1 -Phase 11
$proofs=@(Get-ChildItem artifacts -Directory -Filter 'phase12-install-*'|Where-Object Name -Match '^phase12-install-[a-f0-9]{12}$')
if($proofs.Count -ne 1){throw 'Exactly one V3 install fixture is needed; no existing demo will be used.'}
$source='Kafe2_Demo_'+$proofs[0].Name.Substring('phase12-install-'.Length)
$suffix=[guid]::NewGuid().ToString('N').Substring(0,12)
$name='Kafe2_Demo_'+$suffix
if($name -eq $source){throw 'Dedicated clone required.'}
$restore=(Get-Content scripts/Test-Phase04BackupRestore.ps1 -Raw).Replace('$root=(Split-Path -Parent $PSScriptRoot)','$root=(Get-Location).Path').Replace('$suffix=[guid]::NewGuid().ToString(''N'').Substring(0,12)',('$suffix='''+$suffix+''''))
& ([scriptblock]::Create($restore)) -Source $source *> artifacts/phase12-metrics-restore.log
if(!(Get-Content artifacts/phase12-metrics-restore.log -Raw).Contains('synthetic LocalDB backup verified and restored to a separate database')){throw 'Benchmark fixture restore did not verify.'}
$exe=(Get-Command dotnet -CommandType Application).Source
$port=5192..5200|Where-Object {-not (Get-NetTCPConnection -LocalPort $_ -State Listen -ErrorAction SilentlyContinue)}|Select-Object -First 1
if(!$port){throw 'No free test port; no running site was stopped.'}
$handler=[System.Net.Http.HttpClientHandler]::new()
$handler.UseProxy=$false
$handler.AllowAutoRedirect=$false
$http=[System.Net.Http.HttpClient]::new($handler)
$http.Timeout=[TimeSpan]::FromSeconds(5)
$base="http://127.0.0.1:$port"
function Read-Page([string]$path){
    if(!$path.StartsWith('/') -or $path.StartsWith('//')){throw 'Only literal local request paths allowed.'}
    $r=$http.GetAsync($base+$path).GetAwaiter().GetResult()
    try {
        if([int]$r.StatusCode -ne 200){throw "Unexpected local benchmark response ($([int]$r.StatusCode))."}
        return $r.Content.ReadAsStringAsync().GetAwaiter().GetResult()
    } finally {$r.Dispose()}
}
try {
    'V1 archived Phase 04/08 sequential P95 home/search/availability: 7.4/4.4/8.8 ms (15 requests after warm-up).'
    'V2 archived Phase 08 sequential P95 home/search/availability: 22.76/49.35/11.71 ms (15 requests after warm-up).'
    'Archive and current run differ in fixture and sampling; compare descriptively, not as evidence of capacity or causation.'
    foreach($version in @('V3')){
        $folder=if($version -eq 'V2'){'artifacts/V2/web-acceptance'}else{"artifacts/$version/web"}
        $bundle=(Resolve-Path -LiteralPath $folder).Path
        $start=[Diagnostics.ProcessStartInfo]::new($exe)
        $start.UseShellExecute=$false
        $start.CreateNoWindow=$true
        $start.WorkingDirectory=$bundle
        $start.ArgumentList.Add((Join-Path $bundle 'Kafe2.Web.dll'))
        foreach($key in @($start.EnvironmentVariables.Keys)){if($key -match '^(KAFE2_|ConnectionStrings__|ASPNETCORE_|DOTNET_)'){$start.EnvironmentVariables.Remove([string]$key)}}
        $start.EnvironmentVariables['KAFE2_WEB_SANDBOX']=$name
        $start.EnvironmentVariables['KAFE2_WEB_PREVIEW_PORT']=[string]$port
        $start.EnvironmentVariables['KAFE2_WEB_GROWTH_PREVIEW']='isolated'
        $start.EnvironmentVariables['Logging__LogLevel__Default']='Warning'
        $p=[Diagnostics.Process]::Start($start)
        try{
            for($i=0;$i -lt 100;$i++){
                if($p.HasExited){throw "Benchmark instance for $version exited."}
                $owned=Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue|Where-Object {$_.LocalAddress -eq '127.0.0.1' -and $_.OwningProcess -eq $p.Id}
                if($owned){break}
                Start-Sleep -Milliseconds 150
            }
            if(!$owned){throw "Could not verify ownership of the exact loopback listener for $version."}
            $search='/api/discovery?sort=discount'
            $catalog=(Read-Page $search)|ConvertFrom-Json
            $offer=$catalog.offers|Select-Object -First 1
            if(!$catalog.preview -or !$offer.branchId -or !$offer.offerId){throw "Expected fixture offers missing in $version."}
            $branch=[Guid]$offer.branchId
            $offerId=[Guid]$offer.offerId
            $routes=[ordered]@{Home='/';Search=$search;Availability="/api/discovery/branch/$($branch)?offerId=$offerId&party=2"}
            foreach($key in $routes.Keys){1..3|ForEach-Object {$null=Read-Page $routes[$key]}}
            $times=@{}
            foreach($key in $routes.Keys){$times[$key]=[Collections.Generic.List[double]]::new()}
            foreach($round in 1..30){
                foreach($key in $routes.Keys){
                    $timer=[Diagnostics.Stopwatch]::StartNew()
                    $null=Read-Page $routes[$key]
                    $timer.Stop()
                    $times[$key].Add($timer.Elapsed.TotalMilliseconds)
                }
            }
            foreach($key in $routes.Keys){
                $sorted=@($times[$key]|Sort-Object)
                $p50=[math]::Round($sorted[14],2)
                $p95=[math]::Round($sorted[28],2)
                "$version $key N=30 P50=$p50 ms P95=$p95 ms; HTTP errors=0"
            }
        }finally{if(!$p.HasExited){$p.Kill();$p.WaitForExit()};$p.Dispose()}
    }
    'PASS Phase 12: 90 timed serial loopback requests on V3 with a restored synthetic database; compared descriptively with the Phase 04 and 08 baseline. This is not a production capacity estimate.'
} finally {$http.Dispose()}

