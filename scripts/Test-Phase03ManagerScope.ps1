$ErrorActionPreference='Stop'
$root='http://127.0.0.1:5200'; $base=$root+'/api/discovery/ops';$headers=@{Origin=$root}
function Need($condition,$text){if(!$condition){throw $text}}
function Api($method,$path,$session,$status,$body){
    $p=@{Uri=$base+$path;Method=$method;Headers=$headers;WebSession=$session;SkipHttpErrorCheck=$true;TimeoutSec=8}
    if($null -ne $body){$p.ContentType='application/json';$p.Body=$body|ConvertTo-Json -Compress -Depth 6}
    $r=Invoke-WebRequest @p
    Need ($r.StatusCode -eq $status) "$method $path expected $status, received $($r.StatusCode)"
    if($r.Content -and $r.Headers.'Content-Type' -match 'json'){$json=if($r.Content -is [byte[]]){[Text.Encoding]::UTF8.GetString($r.Content)}else{[string]$r.Content};return ($json|ConvertFrom-Json)}
}

$s=@{}
foreach($role in 'Owner','Marketer','Manager'){
    $s[$role]=New-Object Microsoft.PowerShell.Commands.WebRequestSession
    [void](Api POST '/signin' $s[$role] 200 @{role=$role})
}
$anon=New-Object Microsoft.PowerShell.Commands.WebRequestSession
[void](Api GET '/manager-workspace' $anon 401 $null)
foreach($r in 'Owner','Marketer'){
    [void](Api GET '/manager-workspace' $s[$r] 403 $null)
    [void](Api POST '/manager-integration' $s[$r] 403 @{requestId=[guid]::NewGuid();kind='Map';enable=$true;timeout=8})
}
$m=Api GET '/manager-workspace' $s.Manager 200 $null
Need ($m.PSObject.Properties.Name -contains 'ratings' -and $m.PSObject.Properties.Name -contains 'reports') 'Wrong manager surface'
$input=@{requestId=[guid]::NewGuid();kind='Map';enable=$true;timeout=8}
$one=Api POST '/manager-integration' $s.Manager 200 $input
$two=Api POST '/manager-integration' $s.Manager 200 $input
Need ($one.revision -ge 1 -and $one.revision -eq $two.revision -and $one.live -eq $false) 'Unsafe revision or changed replay.'
$fields=($one.PSObject.Properties.Name|Sort-Object)-join ','
Need ($fields -eq 'live,revision') 'Unexpected settings response fields.'
$changed=$input.Clone();$changed.timeout=9
[void](Api POST '/manager-integration' $s.Manager 409 $changed)
$bad=$input.Clone();$bad.requestId=[guid]::NewGuid();$bad.timeout=46
[void](Api POST '/manager-integration' $s.Manager 409 $bad)
$unknown=$input.Clone();$unknown.requestId=[guid]::NewGuid();$unknown.kind='UnknownProvider'
[void](Api POST '/manager-integration' $s.Manager 400 $unknown)
'PASS: anonymous denied; owner and marketer denied manager reads/writes; saving one sandbox revision is idempotent and mismatched replay rejected; no secret fields or live traffic.'
