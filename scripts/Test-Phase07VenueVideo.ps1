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
$lookup="SELECT CONVERT(varchar(36),s.RoleId) FROM dbo.ScopedRoleAssignments s JOIN dbo.AspNetUsers u ON u.Id=s.UserId WHERE u.UserName LIKE 'PREVIEW-MANAGER-%' AND s.CityId IS NOT NULL AND s.BranchId IS NULL;"
$old=@(Sql $lookup)
$manager=Login 'manager';$a=Owner 1;$b=Owner 2
$new=@(Sql $lookup|Where-Object {$_ -notin $old})
Need ($new.Count -eq 1 -and $new[0] -match '^[a-fA-F0-9-]{36}$') 'Fresh city manager not identifiable'
$role=[guid]::Parse($new[0]).ToString('D')
$ad=Invoke-RestMethod "$path/dashboard" -WebSession $a
$bd=Invoke-RestMethod "$path/dashboard" -WebSession $b
$branch=$ad.branches[0].id;$foreign=$bd.branches[0].id
Need ($branch -and $foreign -and $branch -ne $foreign) 'Two separate test branches required'
$p='/growth-v2/media'
Api $a $p 409 @{action='list';branchId=$branch}|Out-Null
try{
 Sql "UPDATE v2.FeatureActivations SET Enabled=1,Revision=1,ChangedUtc=SYSUTCDATETIME(),ChangedByUserId=(SELECT TOP(1) Id FROM dbo.AspNetUsers ORDER BY Id) WHERE Feature=9;"|Out-Null
 Api $a $p 400 @{action='draft';branchId=$branch;kind=2;alt='Invalid video without duration'}|Out-Null
 Api $b $p 404 @{action='draft';branchId=$branch;kind=1;alt='Unauthorized photo'}|Out-Null
 $sample='Synthetic-photo-'+[Guid]::NewGuid().ToString('N').Substring(0,8)
 Api $a $p 400 @{action='draft';branchId=$branch;kind=1;alt='Invalid PNG';imagePng='bm90IGEgcG5n'}|Out-Null
 $enc=node -e "const z=require('node:zlib'),B=Buffer;function chunk(k,v){let t=B.concat([B.from(k),v]),c=0xffffffff;for(const a of t){c^=a;for(let i=0;i<8;i++)c=c&1?(c>>>1)^0xedb88320:c>>>1}let o=B.alloc(4),e=B.alloc(4);o.writeUInt32BE(v.length);e.writeUInt32BE((~c)>>>0);return B.concat([o,t,e]);}let h=B.alloc(13);h.writeUInt32BE(1,0);h.writeUInt32BE(1,4);h[8]=8;h[9]=6;console.log(B.concat([B.from([137,80,78,71,13,10,26,10]),chunk('IHDR',h),chunk('IDAT',z.deflateSync(B.from([0,255,0,0,255]))),chunk('IEND',B.alloc(0))]).toString('base64'));"
 $draft=Api $a $p 200 @{action='draft';branchId=$branch;kind=1;alt=$sample;imagePng=$enc}
 $img="$base/api/discovery/preview/growth-v2/venue/$branch/media/$($draft.id)"
 $wrong="$base/api/discovery/preview/growth-v2/venue/$foreign/media/$($draft.id)"
 Need ((Invoke-WebRequest $img -TimeoutSec 5 -SkipHttpErrorCheck).StatusCode -eq 404) 'Pending media bytes became public'
 Need ($draft.status -eq 'Pending' -and $draft.id) 'Expected pending metadata'
 $public=Invoke-RestMethod "$base/api/discovery/preview/growth-v2/venue/$branch"
 Need (@($public.media|Where-Object alternativeText -eq $sample).Count -eq 0) 'Unreviewed media reached public response'
 Api $a $p 403 @{action='review';branchId=$branch;asset=$draft.id;approve=$true}|Out-Null
 Api $manager $p 404 @{action='review';branchId=$branch;asset=$draft.id;approve=$true}|Out-Null
 Sql "IF NOT EXISTS(SELECT 1 FROM dbo.Permissions WHERE [Key]='Media.Review') INSERT dbo.Permissions([Key]) VALUES('Media.Review'); INSERT dbo.RolePermissions(RoleId,PermissionKey) VALUES('$role','Media.Review');"|Out-Null
 Api $manager $p 404 @{action='review';branchId=$foreign;asset=$draft.id;approve=$true}|Out-Null
 $accepted=Api $manager $p 200 @{action='review';branchId=$branch;asset=$draft.id;approve=$true}
 $again=Api $manager $p 200 @{action='review';branchId=$branch;asset=$draft.id;approve=$true}
 Need ($accepted.status -eq 'Approved' -and $again.status -eq 'Replayed') 'Scoped review did not persist exactly once'
 $public=Invoke-RestMethod "$base/api/discovery/preview/growth-v2/venue/$branch"
 $m=@($public.media|Where-Object alternativeText -eq $sample)
 Need ($m.Count -eq 1 -and $null -eq $m[0].PSObject.Properties['storageKey']) 'Public media metadata missing or private path exposed'
 Need ($draft.id -in @($public.imageIds)) 'Approved image ID absent'
 $ok=Invoke-WebRequest $img -TimeoutSec 7 -SkipHttpErrorCheck
 Need ($ok.StatusCode -eq 200 -and $ok.Headers.'Content-Type' -match 'image/png' -and [Convert]::ToBase64String($ok.Content) -eq $enc) 'Approved image bytes do not match'
 Need ((Invoke-WebRequest $wrong -TimeoutSec 5 -SkipHttpErrorCheck).StatusCode -eq 404) 'Branch scope broken for photo'

 Api $a $p 400 @{action='draft';branchId=$branch;kind=2;durationSeconds=3;alt='Wrong length';useSampleVideo=$true}|Out-Null
 Api $a $p 400 @{action='draft';branchId=$branch;kind=1;alt='Wrong asset kind';useSampleVideo=$true}|Out-Null
 $video=Api $a $p 200 @{action='draft';branchId=$branch;kind=2;durationSeconds=2;alt='Synthetic silent video';useSampleVideo=$true}
 $vp="$base/api/discovery/preview/growth-v2/venue/$branch/media/$($video.id)"
 Need ((Invoke-WebRequest $vp -TimeoutSec 5 -SkipHttpErrorCheck).StatusCode -eq 404) 'Pending clip playable'
 Api $a $p 403 @{action='review';branchId=$branch;asset=$video.id;approve=$true}|Out-Null
 Api $manager $p 200 @{action='review';branchId=$branch;asset=$video.id;approve=$true}|Out-Null
 $clip=Invoke-WebRequest $vp -TimeoutSec 5 -SkipHttpErrorCheck
 Need ($clip.StatusCode -eq 200 -and $clip.Headers.'Content-Type' -match 'video/mp4' -and [Text.Encoding]::ASCII.GetString($clip.Content,4,4) -eq 'ftyp') 'Public clip not an MP4 fixture'
 $part=Invoke-WebRequest $vp -Headers @{Range='bytes=0-15'} -TimeoutSec 5 -SkipHttpErrorCheck
 Need ($part.StatusCode -eq 206 -and $part.Content.Length -eq 16) 'Browser byte-range unavailable'
 $bad="$base/api/discovery/preview/growth-v2/venue/$foreign/media/$($video.id)"
 Need ((Invoke-WebRequest $bad -TimeoutSec 5 -SkipHttpErrorCheck).StatusCode -eq 404) 'Cross-branch clip playable'
 $pan=Api $a $p 200 @{action='draft';branchId=$branch;kind=3;alt='Synthetic panorama';imagePng=$enc}
 $panPath="$base/api/discovery/preview/growth-v2/venue/$branch/media/$($pan.id)"
 Need ((Invoke-WebRequest $panPath -TimeoutSec 5 -SkipHttpErrorCheck).StatusCode -eq 404) 'Pending panorama readable'
 Api $manager $p 200 @{action='review';branchId=$branch;asset=$pan.id;approve=$true}|Out-Null
 $listed=Invoke-RestMethod "$base/api/discovery/preview/growth-v2/venue/$branch"
 Need (($video.id -in @($listed.videoIds)) -and ($pan.id -in @($listed.imageIds))) 'Public player assets missing'
 Need ((Invoke-WebRequest $panPath -TimeoutSec 5 -SkipHttpErrorCheck).StatusCode -eq 200) 'Approved panorama cannot load'
 'PASS synthetic two-second MP4 and panorama available only after scoped manager approval; MP4 byte ranges work; pending and cross-branch clip stay private.'

}finally{
 Sql "DELETE FROM dbo.RolePermissions WHERE RoleId='$role' AND PermissionKey='Media.Review'; UPDATE v2.FeatureActivations SET Enabled=0,Revision=0,ChangedUtc=NULL,ChangedByUserId=NULL WHERE Feature=9;"|Out-Null
}
'PASS valid PNG retained byte-for-byte; pending and other-branch image returned 404; approved image only; no storage metadata exposed.'
