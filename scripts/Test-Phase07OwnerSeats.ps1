[CmdletBinding()]
param([string]$Database)
$ErrorActionPreference='Stop'
if($Database -notmatch '^Kafe2_Demo_[a-f0-9]{12}$' -or $Database -ne $env:KAFE2_WEB_SANDBOX){throw 'Only current isolated preview DB is allowed'}
$base='http://127.0.0.1:5202'
$path=$base+'/api/discovery/ops'
function Need($condition,$text){if(!$condition){throw $text}}
function Api($session,$leaf,$status,$body,$origin=$base){
 $p=@{Uri="$path$leaf";Method='Post';WebSession=$session;Headers=@{Origin=$origin};ContentType='application/json';Body=($body|ConvertTo-Json -Compress -Depth 12);SkipHttpErrorCheck=$true;TimeoutSec=10}
 $r=Invoke-WebRequest @p
 Need ($r.StatusCode -eq $status) "POST $leaf -> $($r.StatusCode), expected $status"
 if($r.Content -and $r.Headers.'Content-Type' -match 'json'){$r.Content|ConvertFrom-Json}
}
function Login($n){
 $session=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
 Api $session '/signin' 200 @{role=$n}|Out-Null
 $session
}
function Sql([string]$q){
 $r=sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -h -1 -l 8 -Q ("SET NOCOUNT ON; "+$q)
 if($LASTEXITCODE){throw 'Synthetic CMS fixture SQL failed'}
 @($r|Where-Object {$_.Trim()})
}

function Owner([int]$alias){
 $session=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
 Api $session '/signin' 200 @{role='owner';alias=$alias}|Out-Null
 $session
}
$a=Owner 1;$b=Owner 2
$ad=Invoke-RestMethod "$path/dashboard" -WebSession $a
$bd=Invoke-RestMethod "$path/dashboard" -WebSession $b
$branch=$ad.branches[0].id;$foreign=$bd.branches[0].id
Need ($branch -and $foreign -and $branch -ne $foreign) 'Different fixture branches required'
$label='Synthetic table '+[Guid]::NewGuid().ToString('N').Substring(0,8)
$r=@{branchId=$branch;label=$label;seats=4;onlineSeats=3;minutes=60;minimumRial=10000}
$over=$r.Clone();$over.onlineSeats=5
Api $a '/new-seat' 400 $over|Out-Null
Api $b '/new-seat' 403 $r|Out-Null
Api $a '/new-seat' 200 $r|Out-Null
Api $a '/new-seat' 409 $r|Out-Null
$own=Invoke-RestMethod "$path/owner-workspace?branchId=$branch" -WebSession $a
$exact=@($own.seats|Where-Object label -eq $label)
Need ($exact.Count -eq 1 -and $exact[0].onlineSeats -eq 3 -and $exact[0].seats -eq 4) 'Not exact to approved branch capacity'
$other=Invoke-WebRequest "$path/owner-workspace?branchId=$branch" -WebSession $b -SkipHttpErrorCheck -TimeoutSec 7
Need ($other.StatusCode -eq 403) 'Other owner can read new seat'
'PASS owner capacity editor uses the existing scoped V1 rule; bad online capacity, duplicate label and foreign branch rejected.'
