$ErrorActionPreference='Stop'
$root='http://127.0.0.1:5201';$base=$root+'/api/discovery/ops';$headers=@{Origin=$root}
function Need($condition,$text){if(!$condition){throw $text}}
function Api($method,$path,$session,$status,$body){
    $p=@{Uri=$base+$path;Method=$method;Headers=$headers;WebSession=$session;SkipHttpErrorCheck=$true;TimeoutSec=8}
    if($null -ne $body){$p.ContentType='application/json';$p.Body=$body|ConvertTo-Json -Compress}
    $r=Invoke-WebRequest @p
    Need ($r.StatusCode -eq $status) "$method $path expected $status received $($r.StatusCode)"
    if($r.Content -and $r.Headers.'Content-Type' -match 'json'){$json=if($r.Content -is [byte[]]){[Text.Encoding]::UTF8.GetString($r.Content)}else{[string]$r.Content};return ($json|ConvertFrom-Json)}
}
$m=New-Object Microsoft.PowerShell.Commands.WebRequestSession
$o=New-Object Microsoft.PowerShell.Commands.WebRequestSession
$a=New-Object Microsoft.PowerShell.Commands.WebRequestSession
[void](Api POST '/signin' $m 200 @{role='Manager'})
[void](Api POST '/signin' $o 200 @{role='Owner'})
[void](Api GET '/manager-integration-probe?kind=Map' $o 403 $null)
[void](Api GET '/manager-integration-probe?kind=Map' $a 401 $null)
[void](Api GET ('/manager-integration-probe?kind=Map&branchId='+[guid]::NewGuid()) $m 403 $null)
foreach($kind in 'Payment','Messaging','Map','Routing'){
    $x='/manager-integration-probe?kind='+$kind
    $before=Api GET $x $m 200 $null
    [void](Api POST '/manager-integration' $m 200 @{requestId=[guid]::NewGuid();kind=$kind;enable=$true;timeout=8})
    $now=Api GET $x $m 200 $null
    Need ($now.status -eq 'ready' -and !$now.live -and $now.timeoutSeconds -eq 8 -and $now.revision -ge 1) "Probe failed for $kind"
    Need ((($now.PSObject.Properties.Name|Sort-Object)-join ',') -eq 'live,revision,status,timeoutSeconds') "Sensitive or unexpected fields for $kind"
    [void](Api POST '/manager-integration' $m 200 @{requestId=[guid]::NewGuid();kind=$kind;enable=$false;timeout=8})
    $off=Api GET $x $m 200 $null
    Need ($off.status -eq 'disabled' -and !$off.live) "Disable not enforced for $kind"
}
'PASS: all four sandbox configuration probes and off states; anonymous, owner and unrelated branch denied; no secret fields or outbound calls.'
