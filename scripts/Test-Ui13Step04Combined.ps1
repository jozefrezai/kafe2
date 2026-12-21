[CmdletBinding()]
param([switch]$IncludeMarketerSmoke,[switch]$IncludeReportBrowser,[switch]$IncludeOwnerSmoke,[switch]$IncludeOwnerImports,[string]$BuildDirectoryRoot)

$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'This proof requires Windows SQL Server LocalDB and synthetic fixtures.' }
$root = Split-Path -Parent $PSScriptRoot
Set-Location -LiteralPath $root
if (!(Test-Path -LiteralPath 'Kafe2.sln' -PathType Leaf)) { throw 'No KAFE2 solution at the script root.' }
if (Get-ChildItem Env: | Where-Object Name -Like 'KAFE2_*') { throw 'Start from a clean process without application settings.' }
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'

# Reserve space on the drive-letter volumes before creating any run artifacts. This does
# not reclaim space or promise that other processes cannot fill a volume during the run.
function Get-Ui13VolumeRoot([string]$path) {
    $resolved = (Resolve-Path -LiteralPath $path).ProviderPath
    $volume = [IO.Path]::GetPathRoot($resolved)
    if ($volume -notmatch '^[A-Za-z]:\\$') {
        throw "Cannot measure free space for '$resolved'. Use a local drive-letter path for this proof."
    }
    $volume
}
function Get-Ui13FreeBytes([string]$volume) {
    try { [IO.DriveInfo]::new($volume).AvailableFreeSpace }
    catch { throw "Cannot measure free space on $volume : $($_.Exception.Message)" }
}
function Assert-Ui13Space([string]$repoRoot,[string]$buildParent,[string]$tempPath) {
    $buildVolume = Get-Ui13VolumeRoot $buildParent
    $repoVolume = Get-Ui13VolumeRoot $repoRoot
    $tempVolume = Get-Ui13VolumeRoot $tempPath
    $minimum = @{}
    $minimum[$buildVolume] = 2GB
    if ($repoVolume -ne $buildVolume) { $minimum[$repoVolume] = 128MB }
    if ($tempVolume -ne $buildVolume) { $minimum[$tempVolume] = [long]$minimum[$tempVolume] + 512MB }
    foreach ($volume in ($minimum.Keys | Sort-Object)) {
        $free = Get-Ui13FreeBytes $volume
        if ($free -lt $minimum[$volume]) {
            $availableMiB = [Math]::Floor($free / 1MB)
            $requiredMiB = $minimum[$volume] / 1MB
            throw "Insufficient free space on $volume for the combined run: $availableMiB MiB available; at least $requiredMiB MiB required. No run artifacts were created."
        }
    }
}

$nonce = [Guid]::NewGuid().ToString('N').Substring(0,12)
$directory = "artifacts/ui13-04-combined-$nonce"
$build = Join-Path $directory 'build'
$buildParent = $root
if ($BuildDirectoryRoot) {
    if (![IO.Path]::IsPathFullyQualified($BuildDirectoryRoot) -or
        !(Test-Path -LiteralPath $BuildDirectoryRoot -PathType Container)) {
        throw 'Pass an existing absolute build parent directory.'
    }
    $buildParent = (Resolve-Path -LiteralPath $BuildDirectoryRoot).ProviderPath
    $build = Join-Path $buildParent "kafe2-ui13-04-build-$nonce"
    $env:ASPNETCORE_TEST_CONTENTROOT_KAFE2_WEB = (Resolve-Path -LiteralPath (Join-Path $root 'src/Kafe2.Web')).Path
    if (Test-Path -LiteralPath $build) { throw 'The combined build directory must not already exist.' }
}
$packages = Join-Path $HOME '.nuget/packages'
if (!(Test-Path -LiteralPath $packages -PathType Container)) { throw 'Local package cache unavailable; no package download attempted.' }
Assert-Ui13Space $root $buildParent ([IO.Path]::GetTempPath())
New-Item -ItemType Directory -Path $directory -ErrorAction Stop | Out-Null
$build | Set-Content -Encoding utf8 -LiteralPath (Join-Path $directory 'build-location.txt')

$cases = @(
    @{ Name='Kafe2.Step04AdmissionHttp'; Options=@('--browser') }
    @{ Name='Kafe2.Step04AdmissionLifecycle'; Options=@(); ServiceOnly=$true }
    @{ Name='Kafe2.Step04AppearanceHttp'; Options=@() }
    @{ Name='Kafe2.Step04Reports'; Options=@() }
    @{ Name='Kafe2.Step04Regions'; Options=@() }
    @{ Name='Kafe2.Step04Regions'; Label='Kafe2.Step04Regions.MarketerDelegation'; Options=@('--delegation') }
    @{ Name='Kafe2.Step04Regions'; Label='Kafe2.Step04Regions.ReservedCity'; Options=@('--reserved-city') }
    @{ Name='Kafe2.Step04Regions'; Label='Kafe2.Step04Regions.NeighborhoodPages'; Options=@('--neighborhood-pages') }
    @{ Name='Kafe2.Step04Regions'; Label='Kafe2.Step04Regions.Browser'; Options=@('--chrome') }
    @{ Name='Kafe2.Step04Regions'; Label='Kafe2.Step04Regions.StableMap'; Options=@('--stable-map') }
)
if ($IncludeMarketerSmoke) {
    $cases += @{ Name='Kafe2.Step05Operations'; Options=@() }
    $cases += @{ Name='Kafe2.Step05Login'; Options=@() }
}
if ($IncludeOwnerSmoke -and $IncludeOwnerImports) { throw 'Choose one owner mode; full smoke includes import tests.' }
if ($IncludeOwnerSmoke -or $IncludeOwnerImports) {
    $cases += @{ Name='Kafe2.Step06Owner'; Options=@($(if ($IncludeOwnerSmoke) { '--browser' } else { '--owner-imports' })) }
}
if ($IncludeOwnerSmoke) {
    $cases += @{ Name='Kafe2.Step06Owner'; Label='Kafe2.Step06Owner.CustomerRoute'; Options=@('--customer-route') }
}
if ($IncludeReportBrowser) {
    $cases += @{ Name='Kafe2.Step04Reports.Browser'; Options=@('--output', "artifacts/ui13-04-combined-browser-$nonce") }
}
function SourceManifest {
    $paths = @('src','Directory.Build.props','Directory.Packages.props','global.json','NuGet.Config','scripts/Test-Ui13Step04Combined.ps1')
    $paths += @($cases | ForEach-Object { 'tests/' + $_.Name })
    $files = @(& git -c core.quotepath=false ls-files --cached --others --exclude-standard -- @paths)
    if ($LASTEXITCODE -ne 0) { throw 'Could not list source files.' }
    $files | Sort-Object -Unique | ForEach-Object {
        if (Test-Path -LiteralPath $_ -PathType Leaf) {
            (Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash + '  ' + $_
        }
    }
}
# The .deps manifest identifies the runtime asset instead of pinning a package/TFM.
# Limit this early completeness check to the SQL client implicated in the failed run.
function Assert-Ui13SqlClientOutput([string]$name,[string]$bin) {
    $deps = Get-Content -LiteralPath (Join-Path $bin "$name.deps.json") -Raw | ConvertFrom-Json -AsHashtable
    $target = $deps.targets[$deps.runtimeTarget.name]
    $sql = @($target.GetEnumerator() | Where-Object Key -like 'Microsoft.Data.SqlClient/*')
    if ($sql.Count -ne 1) { throw "Expected one SQL client dependency in $name." }
    $assets = @(($sql[0].Value.runtimeTargets ?? @{}).GetEnumerator() | Where-Object {
        $_.Value.assetType -eq 'runtime' -and $_.Value.rid -eq 'win' -and
        [IO.Path]::GetFileName($_.Key) -eq 'Microsoft.Data.SqlClient.dll'
    } | ForEach-Object Key)
    if ($assets.Count -eq 0) { $assets = @('Microsoft.Data.SqlClient.dll') }
    foreach ($asset in $assets) {
        $file = Get-Item -LiteralPath (Join-Path $bin $asset) -ErrorAction SilentlyContinue
        if (!$file -or $file.PSIsContainer -or $file.Length -le 0) {
            throw "Incomplete Release output for $name : missing or empty SQL client runtime '$asset'. Rebuild in a new directory with adequate free space."
        }
    }
}
$before = @(SourceManifest)
$before | Set-Content -Encoding utf8 -LiteralPath (Join-Path $directory 'source-before.sha256')
& git rev-parse HEAD | Set-Content -Encoding utf8 -LiteralPath (Join-Path $directory 'base-commit.txt')
$web = @()
$infrastructure = @()
foreach ($name in @($cases.Name | Select-Object -Unique)) {
    $log = Join-Path $directory ($name + '.build.log')
    & dotnet build ("tests/" + $name) -c Release --artifacts-path $build --source $packages -p:NuGetAudit=false -m:1 2>&1 > $log
    if ($LASTEXITCODE -ne 0) { throw "Release build failed: $log" }

    $bin = Join-Path $build "bin/$name/release"
    Assert-Ui13SqlClientOutput $name $bin
    $infrastructure += (Get-FileHash -LiteralPath (Join-Path $bin 'Kafe2.Infrastructure.dll')).Hash
    if (!($cases | Where-Object { $_.Name -eq $name -and $_.ServiceOnly })) {
        $web += [pscustomobject]@{Suite=$name;Hash=(Get-FileHash -LiteralPath (Join-Path $bin 'Kafe2.Web.dll')).Hash}
    }
}
$web | ForEach-Object { $_.Hash + '  ' + $_.Suite } | Set-Content -Encoding utf8 -LiteralPath (Join-Path $directory 'web-dll.sha256')
if (@($web.Hash | Sort-Object -Unique).Count -ne 1) { throw 'The test projects did not produce identical Web release assemblies.' }
if (@($infrastructure | Sort-Object -Unique).Count -ne 1) { throw 'The test projects did not produce identical Infrastructure release assemblies.' }
$compiled = @(SourceManifest)
$compiled | Set-Content -Encoding utf8 -LiteralPath (Join-Path $directory 'source-compiled.sha256')
if (Compare-Object $before $compiled -CaseSensitive) { throw 'Source changed during build; repeat on stable inputs.' }
foreach ($c in $cases) {
    $name = $c.Name
    $label = $c.Label ?? $name
    $log = Join-Path $directory ($label + '.run.log')
    $testDll = Join-Path $build "bin/$name/release/$name.dll"
    $options = $c.Options
    & dotnet $testDll @options 2>&1 > $log
    $fixtureExit = $LASTEXITCODE
    if ($fixtureExit -ne 0) {
        if ($label -eq 'Kafe2.Step04Reports.Browser' -and (Test-Path -LiteralPath $log -PathType Leaf)) {
            # Report only fixed categories and numeric source positions, never the fixture log.
            $pattern = '(?<timeout>Unhandled exception\. System\.(OperationCanceledException|TaskCanceledException):)|(?<scope>Chrome test failed: (?<portal>global|regional|A|B|none)\s*$)|report-browser\.cjs:(?<line>[0-9]{1,4}):[0-9]{1,4}(?:\)|\s|$)'
            $signals = @(Select-String -LiteralPath $log -Pattern $pattern -AllMatches | ForEach-Object {
                foreach ($entry in $_.Matches) {
                    if ($entry.Groups['timeout'].Success) { 'fixture-timeout' }
                    elseif ($entry.Groups['scope'].Success) { 'chrome-scope=' + $entry.Groups['portal'].Value }
                    elseif ($entry.Groups['line'].Success) { 'browser-source-line=' + $entry.Groups['line'].Value }
                }
            } | Select-Object -Unique -First 8)
            if (!$signals.Count) { $signals = @('unclassified') }
            Write-Host ("Synthetic reports browser failure: exit={0}; {1}" -f $fixtureExit, ($signals -join ", "))
        }
        if ($label -eq 'Kafe2.Step04AdmissionHttp' -and (Test-Path -LiteralPath $log -PathType Leaf)) {
            # Print only a fixed .NET exception category and a numeric position in this fixture.
            $exceptionPattern = 'Unhandled exception\.\s+(?:System(?:\.Net(?:\.Http|\.Sockets)?|\.IO|\.Threading\.Tasks)?|Microsoft\.Data\.SqlClient)\.(?<kind>InvalidOperationException|HttpRequestException|SocketException|TimeoutException|TaskCanceledException|OperationCanceledException|IOException|SqlException|AggregateException):'
            $positionPattern = '[\\/]Kafe2\.Step04AdmissionHttp[\\/]Program\.cs:line (?<line>[0-9]{1,5})(?:\s|$)'
            $failureKind = Select-String -LiteralPath $log -Pattern $exceptionPattern | Select-Object -First 1
            $failurePosition = Select-String -LiteralPath $log -Pattern $positionPattern | Select-Object -First 1
            $kind = if ($failureKind) { $failureKind.Matches[0].Groups['kind'].Value } else { 'unclassified' }
            $line = if ($failurePosition) { $failurePosition.Matches[0].Groups['line'].Value } else { 'unknown' }
            Write-Host ("Synthetic admission failure: exit={0}; category={1}; source-line={2}" -f $fixtureExit,$kind,$line)
        }
        if ($label -eq 'Kafe2.Step05Operations') {
            $kind = 'unknown'
            $position = ''
            try {
                $exceptionPattern = '^Unhandled exception\.\s+(?:System\.(?<kind>Exception|PlatformNotSupportedException|InvalidOperationException|TimeoutException|OperationCanceledException)|System\.Threading\.Tasks\.(?<kind>TaskCanceledException)|System\.Net\.Http\.(?<kind>HttpRequestException)|Microsoft\.Data\.SqlClient\.(?<kind>SqlException)):'
                $positionPattern = '^\s*at\s+.*[\\/]Kafe2\.Step05Operations[\\/]OperationsCheck\.cs:line (?<line>[0-9]{1,5})\s*$'
                $failureKind = Select-String -LiteralPath $log -Pattern $exceptionPattern -CaseSensitive -ErrorAction Stop | Select-Object -First 1
                if ($failureKind) { $kind = $failureKind.Matches[0].Groups['kind'].Value }
                $failurePosition = Select-String -LiteralPath $log -Pattern $positionPattern -CaseSensitive -ErrorAction Stop | Select-Object -First 1
                if ($failurePosition) { $position = '; OperationsCheck.cs:line ' + $failurePosition.Matches[0].Groups['line'].Value }
            } catch {
                # A missing or unreadable log must not expose its path or replace the fixture failure.
            }
            throw ("Step05Operations failed: exit={0}; category={1}{2}" -f $fixtureExit,$kind,$position)
        }
        throw "Test failed: $log"
    }
    "$label passed (Windows; synthetic; Chrome where applicable)."
}
$after = @(SourceManifest)
$after | Set-Content -Encoding utf8 -LiteralPath (Join-Path $directory 'source-after.sha256')
if (Compare-Object $before $after -CaseSensitive) {
    throw 'Source changed during checks. These logs are not a combined same-version pass.'
}
$line = 'Same-source Release verified; not Codex internal-browser acceptance.'
$line | Set-Content -Encoding utf8 -LiteralPath (Join-Path $directory 'result.log')
$line
$directory
