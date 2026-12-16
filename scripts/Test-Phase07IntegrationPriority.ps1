param([switch]$GrowthOff)
$ErrorActionPreference='Stop'
$base='http://127.0.0.1:5202'
$path=$base+'/api/discovery/ops'
function Check($x,$m){if(!$x){throw $m}}
function Send($session,$leaf,$status,$body,$origin=$base){
 $p=@{Method='POST';Uri=($path+$leaf);WebSession=$session;Headers=@{Origin=$origin};ContentType='application/json';Body=($body|ConvertTo-Json -Compress);SkipHttpErrorCheck=$true;TimeoutSec=10}
 $r=Invoke-WebRequest @p
 Check ($r.StatusCode -eq $status) "$leaf expected $status, received $($r.StatusCode): $($r.Content)"
 if($r.Content -and $r.Headers.'Content-Type' -match 'json'){$r.Content|ConvertFrom-Json}
}
$a=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
$m=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
$o=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
$leaf='/growth-v2/integration-priority'
$probe=@{action='probe';kind='Payment'}
if($GrowthOff){
 Send $a $leaf 404 $probe|Out-Null
 Send $m '/signin' 200 @{role='manager'}|Out-Null
 Send $m $leaf 404 $probe|Out-Null
 'PASS no priority endpoint without Growth preview, including for a signed-in manager.'
 return
}
Send $a $leaf 401 $probe|Out-Null
Send $m '/signin' 200 @{role='manager'}|Out-Null
Send $o '/signin' 200 @{role='owner'}|Out-Null
Send $o $leaf 403 $probe|Out-Null
Send $m $leaf 403 $probe 'http://invalid.local'|Out-Null
Send $m $leaf 400 @{action='probe';kind='Unknown'}|Out-Null
$none=Send $m $leaf 200 $probe
Check ($null -eq $none.chosen -and !$none.live) 'Default profile attempted outbound'
$r=@{action='save';kind='Payment';requestId=[guid]::NewGuid();backup=$false;enable=$true;priority=20;timeout=8}
$bad=$r.Clone();$bad.timeout=46
Send $m $leaf 400 $bad|Out-Null
$bad=$r.Clone();$bad.priority=-1
Send $m $leaf 400 $bad|Out-Null
$bad=$r.Clone();$bad.priority=100
Send $m $leaf 400 $bad|Out-Null
$x=Send $m $leaf 200 $r
Check (!$x.live -and !$x.chosen.backup -and $x.chosen.priority -eq 20) 'Initial preference not used'
$b=$r.Clone();$b.requestId=[guid]::NewGuid();$b.backup=$true;$b.priority=4
$first=Send $m $leaf 200 $b
Check (!$first.live -and $first.chosen.backup -and $first.chosen.priority -eq 4 -and $first.chosen.revision -eq 1) 'Lower priority did not win'
$repeat=Send $m $leaf 200 $b
Check ($repeat.chosen.revision -eq 1) 'Duplicate revision'
$changed=$b.Clone();$changed.priority=5
Send $m $leaf 409 $changed|Out-Null
$legacy=Invoke-RestMethod "$path/manager-integration-probe?kind=Payment" -WebSession $m
Check ($legacy.status -eq 'ready' -and !$legacy.live) 'Legacy verification no longer works'
$b.requestId=[guid]::NewGuid();$b.enable=$false
$other=Send $m $leaf 200 $b
Check (!$other.live -and !$other.chosen.backup -and $other.chosen.priority -eq 20 -and !$other.profiles[0].enabled) 'Active backup failed to be skipped on disable'
$reload=Send $m $leaf 200 $probe
Check ($reload.chosen.priority -eq 20 -and $reload.profiles[0].revision -eq 2) 'Read did not use persistent revision'
foreach($kind in 'Messaging','Map','Routing'){
 $local=$r.Clone();$local.kind=$kind;$local.requestId=[guid]::NewGuid()
 $view=Send $m $leaf 200 $local
 Check ($view.chosen.ready -and $view.chosen.priority -eq 20 -and !$view.live) "Local $kind was not ready"
}
'PASS manager-only synthetic payment priority, switch on disable, persisted revisions, replay and tampered scope rejection, messaging/map/routing local readiness. Legacy preview readiness unchanged. No live actions.'
