$d='artifacts/ui13-panels-prep-codex/portal05'
$ErrorActionPreference='Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='true'
$p='tests/Kafe2.Step05Portal'
New-Item -ItemType Directory -Force $d | Out-Null
$bin="$d/build/bin"
foreach($project in @('tools/Kafe2.Demo',$p)){
dotnet build $project -c Release --artifacts-path "$d/build" --source "$HOME/.nuget/packages" -p:NuGetAudit=false *> "$d/$(Split-Path $project -Leaf).log"
if($LASTEXITCODE){Get-Content "$d/$(Split-Path $project -Leaf).log" -Tail 8;exit 1}}
dotnet "$bin/Kafe2.Step05Portal/release/Kafe2.Step05Portal.dll" $bin *> "$d/portal.log"
$c=$LASTEXITCODE
Get-Content "$d/portal.log" -First 14
exit $c

