$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
$out='artifacts/ui13-step03-role-positive'
dotnet build tools/Kafe2.Ui13RoleProof -c Release --artifacts-path "$out/build"
if($LASTEXITCODE){exit $LASTEXITCODE}
$db='Kafe2_Demo_'+[guid]::NewGuid().ToString('N').Substring(0,12)
$marker=[guid]::NewGuid().ToString()
$port=5220..5239 | Where-Object {-not (Get-NetTCPConnection -LocalPort $_ -State Listen -ErrorAction SilentlyContinue)} | Select-Object -First 1
if(-not $port){throw 'No free acceptance port'}
$dir=(Resolve-Path $out).Path.Replace("'","''")
& sqlcmd -S '(localdb)\MSSQLLocalDB' -E -d master -b -Q "CREATE DATABASE [$db] ON PRIMARY (NAME = [$db], FILENAME = N'$dir\$db.mdf') LOG ON (NAME = [${db}_Log], FILENAME = N'$dir\${db}_Log.ldf');"
if($LASTEXITCODE){exit $LASTEXITCODE}
& sqlcmd -S '(localdb)\MSSQLLocalDB' -E -d $db -b -Q "CREATE TABLE dbo.AuthorizedClientAcceptanceMarker(DeploymentId uniqueidentifier NOT NULL PRIMARY KEY); INSERT dbo.AuthorizedClientAcceptanceMarker VALUES('$marker');"
if($LASTEXITCODE){exit $LASTEXITCODE}
$playwright=(Resolve-Path artifacts/ui13-gate01/playwright/node_modules/playwright-core).Path
dotnet "$out/build/bin/Kafe2.Ui13RoleProof/release/Kafe2.Ui13RoleProof.dll" $db $marker $playwright $port 2>&1 | Tee-Object -FilePath $(if($env:KAFE2_UI13_PROOF_MODE -eq "recovery"){"$out/recovery.log"}elseif($env:KAFE2_UI13_PROOF_MODE -eq "branch"){"$out/branch.log"}elseif($env:KAFE2_UI13_PROOF_MODE -eq "switch"){"$out/switch.log"}elseif($env:KAFE2_UI13_PROOF_MODE -eq "visual"){"$out/visual.log"}elseif($env:KAFE2_UI13_PROOF_MODE -eq "direct"){"$out/direct.log"}elseif($env:KAFE2_UI13_PROOF_MODE -eq "direct-auth"){"$out/direct-auth.log"}else{"$out/result.log"})
exit $LASTEXITCODE
