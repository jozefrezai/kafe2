$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$env:KAFE2_DEMO_DATABASE = 'Kafe2_Demo_' + [Guid]::NewGuid().ToString('N').Substring(0,12)
Write-Host 'Kafe2 demo: http://127.0.0.1:5187'
Write-Host 'Local synthetic data only. Press Ctrl+C to stop.'
dotnet run --project .\Kafe2.Demo.csproj --configuration Release --no-launch-profile
exit $LASTEXITCODE
