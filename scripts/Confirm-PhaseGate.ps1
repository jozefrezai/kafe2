[CmdletBinding()]
param(
 [Parameter(Mandatory)][ValidateRange(1,12)][int]$Phase,
 [string]$Root = (Split-Path -Parent $PSScriptRoot)
)
$ErrorActionPreference='Stop'
$Root=(Resolve-Path -LiteralPath $Root).Path
function Resolve-ProjectFile([string]$Relative) {
    if ([string]::IsNullOrWhiteSpace($Relative) -or [IO.Path]::IsPathRooted($Relative)) { throw 'Evidence must be a relative project file.' }
    $full=[IO.Path]::GetFullPath((Join-Path $Root $Relative))
    if (!$full.StartsWith($Root.TrimEnd([IO.Path]::DirectorySeparatorChar)+[IO.Path]::DirectorySeparatorChar,
        [StringComparison]::OrdinalIgnoreCase) -or !(Test-Path -LiteralPath $full -PathType Leaf)) {
        throw "Evidence file missing or outside project: $Relative"
    }
    if ((Get-Item -LiteralPath $full -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "Linked evidence is not accepted: $Relative"
    }
    return $full
}
function Confirm-Hash([string]$File,[string]$Want) {
  if ($Want -notmatch '^[0-9a-fA-F]{64}$' -or (Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash -ne $Want) {
     throw "Outdated or invalid SHA256: $File"
  }
}
for($i=1;$i -le $Phase;$i++){
  $nn=$i.ToString('00'); $version='V'+[int]([math]::Ceiling($i/4))
  $report="docs/Reports/PHASE-$nn.json"
  $r=Get-Content -LiteralPath (Resolve-ProjectFile $report) -Raw -Encoding utf8 | ConvertFrom-Json
  if([string]$r.phase -ne $nn -or $r.version -ne $version){throw "Phase identifier mismatch: $report"}
  $source=Resolve-ProjectFile $r.source
  if($i -le 8){
  $phaseSources=@(Get-ChildItem -LiteralPath (Join-Path $Root 'help') -File -Recurse -Filter "$nn-*.md")
  if($phaseSources.Count -ne 1 -or $phaseSources[0].FullName -ne $source){throw "Phase source path mismatch: $nn"}
  }else{
    # V3 remains at the same gates, but the owner excluded native-client work.
    $v3=@{9='09-database.md';10='10-logic.md';11='11-interface.md';12='12-tests.md'}
    $expected=Resolve-ProjectFile ("docs/Plans/V3-Web/"+$v3[$i])
    if($source -cne $expected){throw "Phase source path mismatch for web-only scope: $nn"}
  }
  Confirm-Hash $source $r.sourceHash
  $sourceIds=@(foreach($line in Get-Content -LiteralPath $source -Encoding utf8){
      if($line -match '^\*\*([PT]\d{2}-\d+)\*\*\s+'){ $Matches[1] }
  })
  if($sourceIds.Count -eq 0 -or @($sourceIds | Sort-Object -Unique).Count -ne $sourceIds.Count){
      throw "Phase $nn has no unique source requirements."
  }
  if($r.gate -ne 'PASS'){throw "Phase $nn has not passed ($($r.gate))."}
  if(@($r.missingIds).Count -or @($r.failedIds).Count -or @($r.blockedIds).Count){throw "Phase $nn has unresolved blockers or failed/missing required checks."}
  $revisions=@($r.codeRevision)
  if($revisions.Count -eq 0){throw "Phase $nn has no code revision evidence."}
  foreach($f in $revisions){Confirm-Hash (Resolve-ProjectFile $f.path) $f.sha256}
  $evidence=@{}
  foreach($e in @($r.evidence)){
    if([string]::IsNullOrWhiteSpace($e.id) -or $evidence.ContainsKey([string]$e.id)){throw "Duplicate or empty evidence id in $nn."}
    Confirm-Hash (Resolve-ProjectFile $e.path) $e.sha256
    $evidence[[string]$e.id]=$e.kind
  }
  $seen=@{}; $parents=@{}; $count=0
  foreach($check in @($r.checks)){
    if([string]::IsNullOrWhiteSpace($check.id) -or $seen.ContainsKey([string]$check.id)){
      throw "Duplicate or empty check id in $nn."
    }
    $seen[[string]$check.id]=$true
    if($check.parentId -ne 'BUILD' -and $check.parentId -notin $sourceIds){throw "Unknown parent requirement in ${nn}: $($check.parentId)"}
    if($check.required -ne $true){continue}
    $count++
    $parents[[string]$check.parentId]=$true
    if($check.result -ne 'VERIFIED' -or @($check.evidenceIds).Count -eq 0){throw "Missing verified evidence for $($check.id)."}
    $kinds=@(foreach($eid in $check.evidenceIds){
      if(!$evidence.ContainsKey([string]$eid)){throw "Unknown evidence $eid in phase $nn."}
      $evidence[[string]$eid]
    })
    if($check.parentId -like 'T*' -and 'test' -notin $kinds){throw "Mandatory test evidence missing for $($check.id)."}
    if($check.parentId -eq 'BUILD' -and 'build' -notin $kinds){throw "Mandatory build evidence missing for phase $nn."}
  }
  foreach($key in ($sourceIds+@('BUILD'))){if(!$parents.ContainsKey($key)){throw "Missing required check mapping for $key."}}
  if($count -eq 0 -or $count -ne $r.requiredCount -or $count -ne $r.verifiedCount){throw "Phase $nn check counts do not match the PASS report."}
  "Verified gate $nn ($count required checks)."
}

