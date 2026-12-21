[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
& ./scripts/Confirm-PhaseGate.ps1 -Phase 10
$o='artifacts/phase11-editor-proof'
[void](New-Item $o -ItemType Directory -Force)
& dotnet build tools/Kafe2.Phase11PlanProof/Kafe2.Phase11PlanProof.csproj --artifacts-path "$o/plan-logic-build" -c Release -p:NuGetAudit=false *> "$o/plan-logic-build.log"
if($LASTEXITCODE){Get-Content "$o/plan-logic-build.log" -Tail 30;exit 1}
$base=Get-Content artifacts/V3-web-baseline.json -Raw|ConvertFrom-Json
$suffix=[guid]::NewGuid().ToString('N').Substring(0,12)
$copy=(Get-Content ./scripts/Test-Phase04BackupRestore.ps1 -Raw).Replace('$root=(Split-Path -Parent $PSScriptRoot)','$root=(Get-Location).Path').Replace('$suffix=[guid]::NewGuid().ToString(''N'').Substring(0,12)',('$suffix='''+$suffix+''''))
$name="Kafe2_Demo_$suffix"
& ([scriptblock]::Create($copy)) -Source $base.Fixture *> "$o/plan-logic-restore.log"
$env:KAFE2_V3_WEB_LOCALDB=$name
$env:KAFE2_PLAN_PROOF_DB=$name
$env:KAFE2_PLAN_PROOF_MARKER=[guid]::NewGuid().ToString()
& dotnet tool run dotnet-ef database update --project src/Kafe2.Infrastructure --startup-project src/Kafe2.Infrastructure --context KafeRestaurantWebDbContext --no-build *> "$o/plan-logic-migrate.log"
if($LASTEXITCODE){Get-Content "$o/plan-logic-migrate.log" -Tail 12;exit 2}
& sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $name -b -Q "CREATE TABLE dbo.Phase11PlanProofMarker(Marker uniqueidentifier NOT NULL); INSERT dbo.Phase11PlanProofMarker VALUES('$env:KAFE2_PLAN_PROOF_MARKER');" *> "$o/plan-fixture-marker.log"
if($LASTEXITCODE){throw 'Synthetic plan marker could not be created'}
& dotnet "$o/plan-logic-build/bin/Kafe2.Phase11PlanProof/release/Kafe2.Phase11PlanProof.dll" *> "$o/plan-logic-proof.log"
$code=$LASTEXITCODE
Get-Content "$o/plan-logic-proof.log" -Tail 44
exit $code
