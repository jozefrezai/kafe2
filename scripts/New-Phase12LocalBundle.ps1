[CmdletBinding()]
param([switch]$VerifyCurrentBuild,[ValidatePattern('^(web|web-r[0-9]{1,3})$')][string]$Candidate='web')
$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
& ./scripts/Confirm-PhaseGate.ps1 -Phase 11
$bundle=Join-Path 'artifacts/V3' $Candidate
$bin=[IO.Path]::GetFullPath($(if($Candidate -eq 'web'){'artifacts/phase12-publish-build'}else{"artifacts/phase12-publish-build-$Candidate"}))
if($VerifyCurrentBuild){
    $dll=Join-Path $bin 'bin/Kafe2.Web/release/Kafe2.Web.dll'
    if((Get-FileHash $dll).Hash -ne (Get-FileHash (Join-Path $bundle 'Kafe2.Web.dll')).Hash){throw 'Existing package is not the current local V3 candidate.'}
} else {
    if(Test-Path $bundle){throw 'Bundle already exists; preserve it or explicitly verify the current candidate.'}
    & dotnet publish src/Kafe2.Web/Kafe2.Web.csproj -c Release -o $bundle --artifacts-path $bin -p:NuGetAudit=false
    if($LASTEXITCODE){throw 'Local publish failed.'}
}
$assets=@('growth-v2.css','growth-v2.html','growth-v2.js','restaurant-customer-plan.css','restaurant-customer-plan.html','restaurant-customer-plan.js','restaurant-customer-wait.css','restaurant-customer-wait.js','restaurant-expenses.html','restaurant-expenses.js','restaurant-finance-print.css','restaurant-finance-print.js','restaurant-finance.css','restaurant-finance.html','restaurant-finance.js','restaurant-manager-models.html','restaurant-manager-models.js','restaurant-offer-cards.mjs','restaurant-offer-guide.css','restaurant-offer-guide.js','restaurant-owner-suggestion.js','restaurant-plan-editor.css','restaurant-plan-editor.html','restaurant-plan-editor.js','restaurant-wait-invitation-clock.mjs')
$target=Join-Path $bundle 'PreviewAssets'
[void](New-Item $target -ItemType Directory -Force)
foreach($folder in @('artifacts','artifacts/V3',$bundle,$target)){if((Get-Item -LiteralPath $folder -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Skip a linked package destination.'}}
foreach($name in $assets){
    $src=Join-Path 'src/Kafe2.Web/PreviewAssets' $name
    $dst=Join-Path $target $name
    if(!(Test-Path -LiteralPath $src -PathType Leaf)){throw 'An approved source asset is missing.'}
    if(!(Test-Path -LiteralPath $dst)){Copy-Item -LiteralPath $src -Destination $dst}
    if(((Get-Item -LiteralPath $dst -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -or (Get-FileHash $src).Hash -ne (Get-FileHash $dst).Hash){throw 'Packaged private preview asset did not match source.'}
}
if(@(Get-ChildItem -LiteralPath $target -Recurse -File | Where-Object Name -NotIn $assets).Count){throw 'Unexpected preview asset.'}
$smoke=(Get-Content scripts/Test-Phase08ReleaseSmoke.ps1 -Raw).Replace('artifacts/V2/web-acceptance',$bundle).Replace('Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)','Set-Location -LiteralPath '+[char]39+(Get-Location).Path+[char]39).Replace('$port = 5298','$port = 5299')
$blocked=@('restaurant-customer-plan.html','restaurant-plan-editor.html','restaurant-manager-models.html','restaurant-expenses.html','restaurant-finance.html')
$smoke=$smoke.Replace('    $null = Check ''/api/discovery/ops/growth-v2/backup-health'' 404','    $null = Check ''/api/discovery/ops/growth-v2/backup-health'' 404
    foreach($page in $blocked){ $null = Check ("/"+$page) 404; $null = Check ("/PreviewAssets/"+$page) 404 }
    foreach($route in @("/customer-plan","/restaurant-finance","/restaurant-expenses","/manager-models","/api/discovery/preview/customer")){$null = Check $route 404}')
& ([scriptblock]::Create($smoke))
'PASS Phase 12: V3 local package has the audited preview assets but does not expose them or customer data with default configuration.'

