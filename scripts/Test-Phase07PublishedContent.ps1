[CmdletBinding()]
param([string]$Database,[switch]$KeepFixtureForBrowser)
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
 $r=sqlcmd -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -h -1 -l 8 -Q ("SET NOCOUNT ON; "+$q)
 if($LASTEXITCODE){throw 'Synthetic CMS fixture SQL failed'}
 @($r|Where-Object {$_.Trim()})
}
$lookup="SELECT CONVERT(varchar(36),s.RoleId) FROM dbo.ScopedRoleAssignments s JOIN dbo.AspNetUsers u ON u.Id=s.UserId WHERE u.UserName LIKE 'PREVIEW-MANAGER-%' AND s.CityId IS NOT NULL AND s.BranchId IS NULL;"
$old=@(Sql $lookup)
$manager=Login 'manager'
$owner=Login 'owner'
$anon=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
$new=@(Sql $lookup|Where-Object {$_ -notin $old})
Need ($new.Count -eq 1 -and $new[0] -match '^[a-fA-F0-9-]{36}$') 'Fresh city permission scope not identifiable'
$granted=[guid]::Parse($new[0]).ToString('D')
$endpoint='/growth-v2/content'
Api $anon $endpoint 401 @{action='list';kind='theme'}|Out-Null
Api $manager $endpoint 403 @{action='list';kind='theme'}|Out-Null
Api $owner $endpoint 403 @{action='list';kind='theme'}|Out-Null
try{
 Sql "IF NOT EXISTS(SELECT 1 FROM dbo.Permissions WHERE [Key]='Content.Publish') INSERT dbo.Permissions([Key]) VALUES('Content.Publish'); INSERT dbo.RolePermissions(RoleId,PermissionKey) VALUES('$granted','Content.Publish');"|Out-Null
 Api $manager $endpoint 403 @{action='list';kind='theme'} 'http://invalid.local'|Out-Null
 Api $manager $endpoint 400 @{action='draft';kind='theme';payload=@{primary='#EEEEEE';background='#FFFFFF';text='#EEEEEE'}}|Out-Null
 Api $manager $endpoint 400 @{action='draft';kind='page';payload=@{title='<b>invalid</b>'}}|Out-Null
 $a=Api $manager $endpoint 200 @{action='draft';kind='theme';payload=@{primary='#006552';background='#FFFFFF';text='#142C26';radius=16;font='Vazirmatn'}}
 $b=Api $manager $endpoint 200 @{action='draft';kind='theme';payload=@{primary='#272E4F';background='#FAFAFA';text='#202020';radius=20}}
 Need ($a.id -ne $b.id -and $b.revision -gt $a.revision) 'Separate draft versions missing'
 Api $manager $endpoint 404 @{action='publish';kind='page';revision=$a.id}|Out-Null
 Api $manager $endpoint 200 @{action='publish';kind='theme';revision=$a.id}|Out-Null
 Api $manager $endpoint 200 @{action='publish';kind='theme';revision=$b.id}|Out-Null
 Api $manager $endpoint 200 @{action='publish';kind='theme';revision=$a.id}|Out-Null
 $x=Api $manager $endpoint 200 @{action='list';kind='theme'}
 $active=@($x.versions|Where-Object published)
 Need ($active.Count -eq 1 -and $active[0].id -eq $a.id) 'Rollback did not restore the prior published version'

 $o=Invoke-RestMethod "$path/dashboard" -WebSession $owner
 $branch=$o.branches[0].id
 Need ($branch -match '^[a-fA-F0-9-]{36}$') 'No synthetic branch'
 $venue="$base/api/discovery/preview/growth-v2/venue/$branch"
 $tag=[guid]::NewGuid().ToString('N').Substring(0,10)
 foreach($kind in @('banner','article','faq')){
   $title="$kind-$tag"
   $draft=Api $manager $endpoint 200 @{action='draft';kind=$kind;payload=@{title=$title;body='Public preview text'}}
   $pre=Invoke-RestMethod $venue
   Need (-not ((@($pre.stories.title)+@($pre.help.faq.question)) -contains $title)) "A $kind draft crossed the publication boundary"
   Api $manager $endpoint 200 @{action='publish';kind=$kind;revision=$draft.id}|Out-Null
   $live=Invoke-RestMethod $venue
   if($kind -eq 'faq'){
     $line=@($live.help.faq|Where-Object question -eq $title)
     Need ($line.Count -eq 1 -and $line[0].answer -eq 'Public preview text') 'Published FAQ missing'
   }else{
     $line=@($live.stories|Where-Object title -eq $title)
     Need ($line.Count -eq 1 -and $line[0].body -eq 'Public preview text' -and $line[0].kind -eq $kind) "Published $kind missing"
   }
   Api $owner $endpoint 403 @{action='publish';kind=$kind;revision=$draft.id}|Out-Null
 }
 $oldPhone=(Invoke-RestMethod $venue).help.configuredSupportPhone
 foreach($bad in @("2025550123","+02025550123","+1202-555-0123","+123","<b>+12025550123</b>")){
  Api $manager $endpoint 400 @{action="draft";kind="supportPhone";payload=@{title="Support";body=$bad}}|Out-Null
 }
 $phone=Api $manager $endpoint 200 @{action="draft";kind="supportPhone";payload=@{title="Support";body="+12025550123"}}
 Need ((Invoke-RestMethod $venue).help.configuredSupportPhone -eq $oldPhone) "Unpublished phone was exposed"
 Api $owner $endpoint 403 @{action="publish";kind="supportPhone";revision=$phone.id}|Out-Null
 Api $manager $endpoint 404 @{action="publish";kind="faq";revision=$phone.id}|Out-Null
 Api $manager $endpoint 200 @{action="publish";kind="supportPhone";revision=$phone.id}|Out-Null
 Need ((Invoke-RestMethod $venue).help.configuredSupportPhone -eq "+12025550123") "Published public phone was absent"
 "PASS phone draft stayed private; invalid values and owner denied; only published synthetic public number returned."
 $layout=@{newsOrder=3;hoursOrder=2;faqOrder=1;newsLink='خبرهای محله';hoursLink='ساعت کافه';faqLink='راهنمای مراجعه'}
 $layoutBody=@{title='ترتیب صفحه';body=($layout|ConvertTo-Json -Compress)}
 $bad=$layout.Clone();$bad.newsOrder=2
 Api $manager $endpoint 400 @{action='draft';kind='layout';payload=@{title='Duplicate';body=($bad|ConvertTo-Json -Compress)}}|Out-Null
 $bad=$layout.Clone();$bad.href='https://invalid.local'
 Api $manager $endpoint 400 @{action='draft';kind='layout';payload=@{title='Unknown external URL';body=($bad|ConvertTo-Json -Compress)}}|Out-Null
 $bad=$layout.Clone();$bad.newsLink='<script>'
 Api $manager $endpoint 400 @{action='draft';kind='layout';payload=@{title='Markup';body=($bad|ConvertTo-Json -Compress)}}|Out-Null
 $v=Api $manager $endpoint 200 @{action='draft';kind='layout';payload=$layoutBody}
 $next=Invoke-RestMethod $venue
 Need (!$next.presentation.sections -and $next.presentation.theme.radius -eq 16 -and $next.presentation.theme.font -eq 'Vazirmatn') 'Draft placement leaked or published appearance missing'
 Api $owner $endpoint 403 @{action='publish';kind='layout';revision=$v.id}|Out-Null
 Api $manager $endpoint 404 @{action='publish';kind='article';revision=$v.id}|Out-Null
 Api $manager $endpoint 200 @{action='publish';kind='layout';revision=$v.id}|Out-Null
 $first=Invoke-RestMethod $venue
 Need (($first.presentation.sections.key -join ',') -eq 'faq,hours,news') 'Order not applied from published snapshot'
 Need ($first.presentation.sections[0].linkLabel -eq $layout.faqLink) 'Approved link label missing'
 $alternate=$layout.Clone();$alternate.newsOrder=1;$alternate.faqOrder=3;$alternate.newsLink=''
 $l2=Api $manager $endpoint 200 @{action='draft';kind='layout';payload=@{title='ترتیب دوم';body=($alternate|ConvertTo-Json -Compress)}}
 Api $manager $endpoint 200 @{action='publish';kind='layout';revision=$l2.id}|Out-Null
 $second=Invoke-RestMethod $venue
 Need ($second.presentation.sections[0].key -eq 'news' -and !$second.presentation.sections[0].linkLabel) 'Second layout or disabled link missing'
 Api $manager $endpoint 200 @{action='publish';kind='layout';revision=$v.id}|Out-Null
 Need (((Invoke-RestMethod $venue).presentation.sections.key -join ',') -eq 'faq,hours,news') 'Previous live layout was not restored'
 'PASS public city layout withheld drafts; invalid priority, external target and markup denied; saved order, internal link labels and rollback verified; published color/font/radius present.'
 $brand=@{logo='cup';season='nowruz';motion='fade';mapOpacity=45}
 $body=@{title='نشان شعبه';body=($brand|ConvertTo-Json -Compress)}
 foreach($variant in @(@{mapOpacity=10},@{mapOpacity=105},@{logo='http://invalid.local/icon.svg'},@{season='unknown'},@{motion='continuous'})){
  $bad=$brand.Clone();foreach($k in $variant.Keys){$bad[$k]=$variant[$k]}
  Api $manager $endpoint 400 @{action='draft';kind='brand';payload=@{title='Invalid';body=($bad|ConvertTo-Json -Compress)}}|Out-Null
 }
 $brandVersion=Api $manager $endpoint 200 @{action='draft';kind='brand';payload=$body}
 Need (!$((Invoke-RestMethod $venue).presentation.brand)) 'Unpublished brand was exposed'
 Api $owner $endpoint 403 @{action='publish';kind='brand';revision=$brandVersion.id}|Out-Null
 Api $manager $endpoint 200 @{action='publish';kind='brand';revision=$brandVersion.id}|Out-Null
 $visible=(Invoke-RestMethod $venue).presentation.brand
 Need ($visible.logo -eq 'cup' -and $visible.season -eq 'nowruz' -and $visible.motion -eq 'fade' -and $visible.mapOpacity -eq 45) 'Published brand settings not visible'
 $replacement=@{logo='none';season='yalda';motion='off';mapOpacity=85}
 $secondBrand=Api $manager $endpoint 200 @{action='draft';kind='brand';payload=@{title='گزینهٔ دوم';body=($replacement|ConvertTo-Json -Compress)}}
 Api $manager $endpoint 200 @{action='publish';kind='brand';revision=$secondBrand.id}|Out-Null
 Need ((Invoke-RestMethod $venue).presentation.brand.opacity -eq $null -and (Invoke-RestMethod $venue).presentation.brand.mapOpacity -eq 85) 'New approved map opacity not visible'
 Api $manager $endpoint 200 @{action='publish';kind='brand';revision=$brandVersion.id}|Out-Null
 Need ((Invoke-RestMethod $venue).presentation.brand.mapOpacity -eq 45) 'Prior brand was not restored'
 $style=(Invoke-WebRequest "$base/growth-v2.css").Content
 Need ($style -match '\(prefers-reduced-motion:no-preference\)' -and $style -match '170ms ease-out 1') 'Motion preference guard absent'
 'PASS allowlisted logo, seasonal preset, one-shot reduced-motion-aware fade, map foreground range and immutable rollback; invisible until publication.'
 $deliveryCount=(Sql 'SELECT COUNT(*) FROM v2.GrowthDeliveries;') -join ''
 foreach($bad in @('ساعت {{unknown}}','{{branch}', '<strong>ماک</strong>',('x'*121))){
   Api $manager $endpoint 400 @{action='draft';kind='noticeSms';payload=@{title='Bad';body=$bad}}|Out-Null
 }
 $first=Api $manager $endpoint 200 @{action='draft';kind='noticeSms';payload=@{title='یادآوری سانس';body='سانس شما در {{branch}} در {{date}} ثبت شد.'}}
 $second=Api $manager $endpoint 200 @{action='draft';kind='noticeSms';payload=@{title='یادآوری خرید';body='مبلغ بسته {{amount}} است.'}}
 Api $owner $endpoint 403 @{action='publish';kind='noticeSms';revision=$first.id}|Out-Null
 Api $manager $endpoint 404 @{action='publish';kind='noticeInbox';revision=$first.id}|Out-Null
 Api $manager $endpoint 200 @{action='publish';kind='noticeSms';revision=$second.id}|Out-Null
 Api $manager $endpoint 200 @{action='publish';kind='noticeSms';revision=$first.id}|Out-Null
 $sms=Api $manager $endpoint 200 @{action='list';kind='noticeSms'}
 Need (($sms.versions|Where-Object published).id -eq $first.id) 'Preview template rollback failed'
 $inbox=Api $manager $endpoint 200 @{action='draft';kind='noticeInbox';payload=@{title='پیام داخل برنامه';body='سانس نمونه در {{branch}}'}}
 Need ($inbox.id -ne $first.id) 'Templates not separated by channel'
 Need (((Sql 'SELECT COUNT(*) FROM v2.GrowthDeliveries;') -join '') -eq $deliveryCount) 'Editing a preview template queued a customer message'
 'PASS inbox and SMS preview templates are versioned independently; bad placeholders, long templates and owner edits denied; rollback without sending or queueing.'
 $miss=Invoke-WebRequest "$base/api/discovery/preview/growth-v2/venue/00000000-0000-0000-0000-000000000001" -SkipHttpErrorCheck
 Need ($miss.StatusCode -eq 404) 'Unknown branch did not remain private'
 'PASS public endpoint withheld all three drafts; only a city manager published readable banner, article and FAQ; unknown branch stayed private.'

}finally{
 if(!$KeepFixtureForBrowser){Sql "DELETE FROM dbo.RolePermissions WHERE RoleId='$granted' AND PermissionKey='Content.Publish';"|Out-Null}
}
'PASS CMS allowed only the explicitly granted city manager, rejected low contrast and markup, saved two drafts and restored exactly one prior version.'

