[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit
)
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or $PSVersionTable.PSVersion.Major -lt 7) {
    throw 'Windows with PowerShell 7 and SQL Server Express LocalDB is required.'
}
$root = (Resolve-Path -LiteralPath (Split-Path -Parent $PSScriptRoot)).ProviderPath
if ((Split-Path -Leaf $root) -notmatch '^Kafe2_Phase13_SQL_[a-f0-9]{12}$') {
    throw 'Use a NEW isolated Git checkout named Kafe2_Phase13_SQL_<12 hex characters>; never run from the existing project.'
}
Set-Location -LiteralPath $root
if (!(Test-Path -LiteralPath 'Kafe2.sln' -PathType Leaf)) { throw 'Isolated repository not available.' }
$top = (& git rev-parse --show-toplevel).Trim()
if ($LASTEXITCODE -ne 0 -or [IO.Path]::GetFullPath($top) -ne $root) { throw 'No exact isolated Git repository root.' }
$head = (& git rev-parse HEAD).Trim()
if ($LASTEXITCODE -ne 0 -or $head -ne $ExpectedCommit) { throw 'Checkout does not match the reviewed private GitHub revision.' }
$origin = (& git remote get-url origin).Trim()
if ($LASTEXITCODE -ne 0 -or $origin -notmatch '^(https://github\.com/jozefrezai/kafe2(?:\.git)?|git@github\.com:jozefrezai/kafe2\.git)$') {
    throw 'Expected the authorized GitHub repository origin.'
}
if (& git status --porcelain --untracked-files=normal) { throw 'Checkout must be clean before the fixture run.' }
if (Get-ChildItem Env: | Where-Object { $_.Name -like 'KAFE2_*' -or $_.Name -like 'ConnectionStrings__*' }) {
    throw 'Use a clean PowerShell process without existing application or database settings.'
}
if (!(Get-Command dotnet -ErrorAction SilentlyContinue) -or !(Get-Command SqlLocalDB.exe -ErrorAction SilentlyContinue)) {
    throw 'The .NET 10 SDK and SQL Server LocalDB must be installed before running.'
}
if (!((& dotnet --list-sdks) -match '^10\.0\.')) { throw '.NET 10 SDK was not found.' }
& SqlLocalDB.exe info MSSQLLocalDB
if ($LASTEXITCODE -ne 0) { throw 'Expected the standard LocalDB instance; do not substitute a remote database.' }

# Each of these seven independently creates, migrates, and deletes its own
# random Kafe2_Test_Phase01_* database. No original project database is read.
# The separate sentinel enables the established LocalDbFact discovery guard.
$names = @(
    'GlobalOfferFloorLocalDbTests',
    'ZeroDueCheckoutLocalDbTests',
    'ZeroDuePreorderLocalDbTests',
    'CafeRegistrationConsentLocalDbTests',
    'PendingCafeRegistrationLocalDbTests',
    'OwnerOtpPurposeLocalDbTests',
    'CommissionScheduleVersionLocalDbTests'
)
$filter = ($names | ForEach-Object { "FullyQualifiedName~Kafe2.UnitTests.$_" }) -join '|'
$nonce = [Guid]::NewGuid().ToString('N').Substring(0,12)
$directory = Join-Path $root "artifacts/phase13-new-sql-$nonce"
New-Item -ItemType Directory -Path $directory -ErrorAction Stop | Out-Null
$env:KAFE2_TEST_DATABASE = "Kafe2_Test_Phase01_$nonce"
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
try {
    & dotnet restore tests/Kafe2.UnitTests/Kafe2.UnitTests.csproj
    if ($LASTEXITCODE -ne 0) { throw 'Dependency restore failed.' }
    & dotnet test tests/Kafe2.UnitTests/Kafe2.UnitTests.csproj -c Release --no-restore --filter $filter "--results-directory=$directory" '--logger=trx;LogFileName=phase13-new-sql.trx'
    $exitCode = $LASTEXITCODE
    $trxPath = Join-Path $directory 'phase13-new-sql.trx'
    if (!(Test-Path -LiteralPath $trxPath -PathType Leaf)) { throw 'No test evidence was produced.' }
    [xml]$trx = Get-Content -LiteralPath $trxPath -Raw
    $c = $trx.TestRun.ResultSummary.Counters
    if (!$c) { throw 'No test counters in the evidence.' }
    $result = [ordered]@{
        sourceCommit=$head; total=[int]$c.total; executed=[int]$c.executed; passed=[int]$c.passed;
        failed=[int]$c.failed; notExecuted=[int]$c.notExecuted; exitCode=$exitCode
    }
    $result | ConvertTo-Json | Set-Content -Encoding utf8 -LiteralPath (Join-Path $directory 'result.json')
    $result | ConvertTo-Json
    if ($exitCode -ne 0 -or $result.total -ne $names.Count -or $result.executed -ne $names.Count -or
        $result.passed -ne $names.Count -or $result.failed -ne 0 -or $result.notExecuted -ne 0) {
        throw 'The priority SQL acceptance suite is not green; inspect the exact TRX. Do not enable release gates.'
    }
} finally {
    Remove-Item Env:KAFE2_TEST_DATABASE -ErrorAction SilentlyContinue
}
