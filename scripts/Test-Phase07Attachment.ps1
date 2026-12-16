[CmdletBinding()]
param([string]$Database)
$ErrorActionPreference='Stop'
if($Database -notmatch '^Kafe2_Demo_[a-f0-9]{12}$' -or $Database -ne $env:KAFE2_WEB_SANDBOX){throw 'Only current isolated preview DB is allowed'}
$base='http://127.0.0.1:5202'
$customer='/api/discovery/preview'
$staff='/api/discovery/ops'
function Need($condition,$text){if(!$condition){throw $text}}
function Api($session,$leaf,$status,$body,$origin=$base){
 $p=@{Uri=$base+$leaf;Method='Post';WebSession=$session;Headers=@{Origin=$origin};ContentType='application/json';Body=($body|ConvertTo-Json -Compress -Depth 12);SkipHttpErrorCheck=$true;TimeoutSec=10}
 $r=Invoke-WebRequest @p
 Need ($r.StatusCode -eq $status) "POST $leaf ($($body.action)) -> $($r.StatusCode), expected $status"
 if($r.Content -and $r.Headers.'Content-Type' -match 'json'){$r.Content|ConvertFrom-Json}
}
function Login($n){
 $session=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
 if($n -is [string]){Api $session "$staff/signin" 200 @{role=$n}|Out-Null}
 else{
  $c=Api $session "$customer/challenge" 200 @{account=$n}
  Api $session "$customer/signin" 200 @{account=$n;challenge=$c.challenge;code=$c.sampleCode}|Out-Null
 }
 $session
}
function Sql([string]$q){
 $r=sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -h -1 -l 8 -Q ("SET NOCOUNT ON; "+$q)
 if($LASTEXITCODE){throw ("Synthetic support fixture SQL failed: "+($r -join " "))}
 @($r|Where-Object {$_.Trim()})
}

$one=Login 1
$two=Login 2
$staffCaller=Login 'owner'
$ce="$customer/growth-v2/chat";$se="$staff/growth-v2/chat"
try{
 Sql "UPDATE v2.FeatureActivations SET Enabled=1,Revision=1,ChangedUtc=SYSUTCDATETIME(),ChangedByUserId=(SELECT TOP(1)Id FROM dbo.AspNetUsers ORDER BY Id) WHERE Feature=12;"|Out-Null
 $th=Api $one $ce 200 @{action='open';subject='Synthetic file fixture'}
 Need ($th.id -match '^[0-9a-fA-F-]{36}$') 'Synthetic thread invalid'
 $thread=[guid]::Parse($th.id).ToString('D')
 Api $one $ce 400 @{action='reply';thread=$thread;message='Bad image';imagePng='bm90IGEgcG5n'}|Out-Null
 $enc=node -e "const z=require('node:zlib'),B=Buffer;function chunk(k,v){let t=B.concat([B.from(k),v]),c=0xffffffff;for(const a of t){c^=a;for(let i=0;i<8;i++)c=c&1?(c>>>1)^0xedb88320:c>>>1}let o=B.alloc(4),e=B.alloc(4);o.writeUInt32BE(v.length);e.writeUInt32BE((~c)>>>0);return B.concat([o,t,e]);}let h=B.alloc(13);h.writeUInt32BE(1,0);h.writeUInt32BE(1,4);h[8]=8;h[9]=6;console.log(B.concat([B.from([137,80,78,71,13,10,26,10]),chunk('IHDR',h),chunk('IDAT',z.deflateSync(B.from([0,255,0,0,255]))),chunk('IEND',B.alloc(0))]).toString('base64'));"
 if($LASTEXITCODE){throw 'Test image generator failed'}
 $bytes=[Convert]::FromBase64String($enc);$bytes[33]=$bytes[33] -bxor 1
 Api $one $ce 400 @{action='reply';thread=$thread;message='Corrupt image';imagePng=[Convert]::ToBase64String($bytes)}|Out-Null
 Api $one $ce 200 @{action='reply';thread=$thread;message='Synthetic PNG';imagePng=$enc}|Out-Null
 $read=Api $one $ce 200 @{action='read';thread=$thread}
 Need (@($read.messages).Count -eq 1 -and @($read.attachments).Count -eq 1) 'Successful attachment missing or invalid attempts recorded'
 $id=$read.attachments[0].id
 Need ($null -eq $read.attachments[0].PSObject.Properties['privateStorageKey']) 'Secret storage path leaked'
 Api $two $ce 404 @{action='download';thread=$thread;attachment=$id}|Out-Null
 Api $staffCaller $se 403 @{action='download';thread=$thread;attachment=$id}|Out-Null
 $bad=Api $one $ce 404 @{action='download';thread=$thread;attachment=[Guid]::NewGuid()}
 $res=Invoke-WebRequest -Uri "$base$ce" -Method Post -WebSession $one -Headers @{Origin=$base} -ContentType 'application/json' -Body (@{action='download';thread=$thread;attachment=$id}|ConvertTo-Json -Compress) -SkipHttpErrorCheck -TimeoutSec 10
 Need ($res.StatusCode -eq 200 -and $res.Headers.'Content-Disposition' -match 'attachment' -and $res.Content -is [byte[]] -and [Convert]::ToBase64String($res.Content) -eq $enc) 'Scoped attachment did not match original data'
}finally{
 Sql 'UPDATE v2.FeatureActivations SET Enabled=0,Revision=0,ChangedUtc=NULL,ChangedByUserId=NULL WHERE Feature=12;'|Out-Null
}
'PASS bounded PNG and checksum validated, original private file downloaded byte-for-byte, corrupt payload and other customer/staff rejected.'
