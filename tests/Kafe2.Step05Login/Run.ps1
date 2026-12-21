$ErrorActionPreference='Stop'
$p='tests/Kafe2.Step05Login'
$d='artifacts/ui13-panels-prep-codex/portal05'
New-Item -ItemType Directory -Force $d | Out-Null
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='true'
dotnet build $p -c Release --artifacts-path "$d/build" --source "$HOME/.nuget/packages" -p:NuGetAudit=false *> "$d/build.log"
if($LASTEXITCODE){Get-Content "$d/build.log" -Tail 8;exit 1}
$bin="$d/build/bin/Kafe2.Step05Login/release"
git rev-parse HEAD | Set-Content "$d/version.txt"
dotnet --version | Add-Content "$d/version.txt"
Get-FileHash "$bin/Kafe2.Web.dll","$bin/Kafe2.Step05Login.dll","src/Kafe2.Web/Ui13MarketerOperations.cs","$p/ViewCheck.cs","$p/login.cjs","src/Kafe2.Web/wwwroot/ui13-organization.js","src/Kafe2.Web/wwwroot/ui13-marketer-operations.js","src/Kafe2.Web/Ui13OrganizationPortal.cs" | ForEach-Object {$_.Hash+' '+(Resolve-Path $_.Path -Relative)} | Add-Content "$d/version.txt"
dotnet "$bin/Kafe2.Step05Login.dll" *> "$d/result.log"
$c=$LASTEXITCODE
Get-Content "$d/result.log" -Tail 22
exit $c


