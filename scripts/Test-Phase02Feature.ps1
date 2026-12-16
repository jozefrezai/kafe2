[CmdletBinding()]
param([string]$Filter = 'FullyQualifiedName~BookingRescheduleLocalDbTests')
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
if (!(Test-Path -LiteralPath 'Kafe2.sln' -PathType Leaf) -or [string]::IsNullOrWhiteSpace($Filter)) { throw 'Expected KAFE2 and a test filter.' }
$oldTest = $env:KAFE2_TEST_DATABASE
$oldDesign = $env:KAFE2_DESIGN_SQL
$instance = '(localdb)\MSSQLLocalDB'
$testName = 'Kafe2_Test_Phase01_' + [Guid]::NewGuid().ToString('N').Substring(0,12)
function Invoke-VerifiedDotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet failed (exit $LASTEXITCODE)." }
}
try {
    $existing = & sqlcmd -S $instance -E -d master -b -l 8 -h -1 -W -Q "SET NOCOUNT ON; SELECT CASE WHEN DB_ID('$testName') IS NULL THEN 0 ELSE 1 END;"
    if ($LASTEXITCODE -ne 0 -or ($existing -join '').Trim() -ne '0') { throw 'Could not verify an unused test database name.' }
    $env:KAFE2_TEST_DATABASE = $testName
    $env:KAFE2_DESIGN_SQL = "Server=$instance;Database=$testName;Integrated Security=true;TrustServerCertificate=true;Connect Timeout=10"
    "Focused tests: $Filter | $testName"
    Invoke-VerifiedDotnet build Kafe2.sln -c Release
    Invoke-VerifiedDotnet tool run dotnet-ef database update --project src/Kafe2.Infrastructure --startup-project src/Kafe2.Infrastructure --context KafeDbContext --configuration Release --no-build
    Invoke-VerifiedDotnet test Kafe2.sln -c Release --no-build --filter $Filter
} finally {
    $env:KAFE2_TEST_DATABASE = $oldTest
    $env:KAFE2_DESIGN_SQL = $oldDesign
}
