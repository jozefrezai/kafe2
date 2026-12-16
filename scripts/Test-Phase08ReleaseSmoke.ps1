[CmdletBinding()]
param([ValidateSet('artifacts/V2/web','artifacts/V2/web-acceptance')][string]$Bundle='artifacts/V2/web-acceptance')
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
$release = (Resolve-Path -LiteralPath $Bundle).Path
$port = 5298
$base = "http://127.0.0.1:$port"
$files = @(Get-ChildItem -LiteralPath $release -Recurse -File)
$required = @('Kafe2.Web.dll','Kafe2.Web.deps.json','Kafe2.Web.runtimeconfig.json','wwwroot\index.html','wwwroot\manifest.webmanifest','wwwroot\offline.html','wwwroot\fonts\Vazirmatn.woff2')
foreach($part in $required) {
    if (!(Test-Path -LiteralPath (Join-Path $release $part) -PathType Leaf)) { throw "Required artifact is missing: $part" }
}
foreach($file in $files) {
    $relative = $file.FullName.Substring($release.Length + 1)
    if ($relative -match '(^|[\\/])(\.git|help|secrets|uploads|evidence|V2|V3)([\\/]|$)' -or
        $file.Name -match '(?i)^\.env(?:\.|$)|^appsettings\.Local\.|^Kafe2\.(UnitTests|Demo)\.|[.](mdf|ldf|bak|pfx|pem|key|snk|cer)$') {
        throw 'Unexpected private or non-release file in the bundle.'
    }
}
foreach ($file in $files | Where-Object Name -Like 'appsettings*.json') {
    $config = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json
    $unknown = @($config.PSObject.Properties.Name | Where-Object { $_ -notin @('Logging','AllowedHosts') })
    if ($unknown.Count) { throw 'Unexpected configuration keys in the bundle.' }
}
$process = $null
$start = New-Object System.Diagnostics.ProcessStartInfo
$start.FileName = (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
$start.Arguments = "Kafe2.Web.dll --urls $base"
$start.WorkingDirectory = $release
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
foreach ($key in @($start.EnvironmentVariables.Keys)) {
    if ($key -match '^(KAFE2_|ConnectionStrings__|ASPNETCORE_|DOTNET_)') { $start.EnvironmentVariables.Remove([string]$key) }
}
try {
    if (Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue) { throw 'Dedicated port is occupied; no existing process stopped.' }
    $process = [Diagnostics.Process]::Start($start)
    for ($i=0; $i -lt 30; $i++) {
        if ($process.HasExited) { throw 'Release exited before serving.' }
        $listener = Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue | Where-Object { $_.OwningProcess -eq $process.Id -and $_.LocalAddress -eq '127.0.0.1' }
        if ($listener) { break }
        Start-Sleep -Milliseconds 250
    }
    if (!$listener) { throw 'Release listener verification failed.' }
    function Check([string]$Path,[int]$Expected) {
        try {
            $r = Invoke-WebRequest -UseBasicParsing -Uri ($base+$Path) -TimeoutSec 5
            $status = [int]$r.StatusCode
        } catch {
            if (!$_.Exception.Response) { throw }
            $status = [int]$_.Exception.Response.StatusCode
        }
        if ($status -ne $Expected) { throw "Unexpected HTTP $status for $Path" }
        Write-Host "$status $Path"
        if ($r) { return $r.Content }
    }
    $null = Check '/' 200
    $null = Check '/manifest.webmanifest' 200
    $null = Check '/offline.html' 200
    $result = (Check '/api/discovery' 200) | ConvertFrom-Json
    if ($result.preview -ne $false -or @($result.offers).Count -ne 0) { throw 'Synthetic offers leaked outside sandbox.' }
    $maps = (Check '/api/discovery/map-provider' 200) | ConvertFrom-Json
    if ($maps.enabled -ne $false) { throw 'External map unexpectedly enabled.' }
    $null = Check '/api/v1/cities' 404
    $null = Check '/api/discovery/session' 404
    foreach($part in 'growth-v2.html','growth-v2.css','growth-v2.js'){
        $src=Join-Path 'src/Kafe2.Web/PreviewAssets' $part
        $dst=Join-Path (Join-Path $release 'PreviewAssets') $part
        if((Get-FileHash $src).Hash -ne (Get-FileHash $dst).Hash){throw 'Preview source mismatch'}
        $null = Check "/$part" 404
        $null = Check "/PreviewAssets/$part" 404
    }
    $null = Check '/api/discovery/ops/growth-v2/backup-health' 404
    "Package: $($files.Count) files; required assets confirmed; private-file/config guard passed."
    "Smoke only: sample routes disabled; no production DB, authentication, payment or external integrations tested."
} finally {
    if ($process -and !$process.HasExited) { $process.Kill(); $process.WaitForExit() }
    if ($process) { $process.Dispose() }
}
