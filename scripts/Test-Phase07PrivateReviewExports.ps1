param([string]$Database)
$ErrorActionPreference="Stop"
if($Database -notmatch "\AKafe2_Demo_[a-f0-9]{12}\z" -or $Database -cne $env:KAFE2_WEB_SANDBOX){throw "Only current synthetic preview database"}
$Base="http://127.0.0.1:5202"
$root=$Base; $customer='/api/discovery/preview';$staff='/api/discovery/ops';$headers=@{Origin=$root}
function Need($condition,$text){if(!$condition){throw $text}}
function Api($method,$path,$session,$status,$body){
    $p=@{Uri=$root+$path;Method=$method;Headers=$headers;WebSession=$session;SkipHttpErrorCheck=$true;TimeoutSec=8}
    if($null -ne $body){$p.ContentType='application/json';$p.Body=$body|ConvertTo-Json -Compress -Depth 6}
    $r=Invoke-WebRequest @p
    Need ($r.StatusCode -eq $status) "$method $path expected $status, received $($r.StatusCode)"
    if($r.Content -and $r.Headers.'Content-Type' -match 'json'){
        $json=if($r.Content -is [byte[]]){[Text.Encoding]::UTF8.GetString($r.Content)}else{[string]$r.Content}
        return ($json|ConvertFrom-Json)
    }
}
$s=@{}
foreach($role in 'Owner','Marketer','Manager'){
    $s[$role]=New-Object Microsoft.PowerShell.Commands.WebRequestSession
    [void](Api POST "$staff/signin" $s[$role] 200 @{role=$role})
}
$client=New-Object Microsoft.PowerShell.Commands.WebRequestSession
$otp=Api POST "$customer/challenge" $client 200 @{account=1}
[void](Api POST "$customer/signin" $client 200 @{account=1;challenge=$otp.challenge;code=$otp.sampleCode;deviceLabel='Phase 3 browser fixture'})
$owner=Api GET "$staff/dashboard" $s.Owner 200 $null
$d=Api GET '/api/discovery' $client 200 $null
$offer=$d.offers|Where-Object {$_.branchId -in $owner.branches.id}|Select-Object -First 1
Need ($null -ne $offer) 'No available owner branch fixture'
$branch=$offer.branchId
$slots=Api GET "/api/discovery/branch/${branch}?offerId=$($offer.offerId)&party=2" $client 200 $null
Need (@($slots.slots).Count -gt 0) 'No reservation slot fixture'
$start=Api POST "$customer/purchase" $client 200 @{requestId=[guid]::NewGuid();branchId=$branch;offerId=$offer.offerId;startsUtc=$slots.slots[0].startsUtc;party=2}
Need ($start.sample -and $start.attemptId) 'Not a sandbox payment'
$receipt=Api POST "$customer/receipt" $client 200 @{attemptId=$start.attemptId;simulation='ok'}
Need ($receipt.sample -and $receipt.confirmed) 'Sandbox checkout not confirmed'
$pin=Api POST "$customer/pin" $client 200 @{bookingId=$receipt.bookingId}
Need ($pin.sample -and $pin.qrPng) 'Sample QR missing'
$admit=@{bookingId=$receipt.bookingId;pin=$pin.pin;format='pin'}
[void](Api POST "$staff/owner-arrival" $s.Marketer 403 $admit)
$a=Api POST "$staff/owner-arrival" $s.Owner 200 $admit
Need ($a.status -eq 'Recorded') 'Expected first owner check-in'
$again=Api POST "$staff/owner-arrival" $s.Owner 200 $admit
Need ($again.status -eq 'AlreadyRecorded') 'Second check-in should not repeat'
$w=Api GET "$staff/owner-workspace?branchId=$branch" $s.Owner 200 $null
$b=$w.bookings | Where-Object bookingId -eq $receipt.bookingId | Select-Object -First 1
Need ($b.state -eq 'Arrived' -and $b.purchaseId) 'No owner arrival purchase'
$one=$s.Owner;$manager=$s.Manager
$two=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
Api POST "$staff/signin" $two 200 @{role='Owner';alias=2}|Out-Null
$other=(Api GET "$staff/dashboard" $two 200 $null).branches[0].id
Need ($other -and $other -ne $branch) 'Fixture owner scopes not distinct'
Api POST "$staff/growth-v2/owner" $one 404 @{action='list';branchId=$other}|Out-Null
Api POST "$staff/growth-v2/owner" $two 404 @{action='list';branchId=$branch}|Out-Null
$area=[guid]::NewGuid().ToString('D');$slug='privacy-'+$area.Substring(0,8)
$sql="SET NOCOUNT ON; DECLARE @c uniqueidentifier=(SELECT CityId FROM dbo.Branches WHERE Id='$branch'),@m uniqueidentifier=(SELECT Id FROM dbo.AspNetUsers WHERE UserName LIKE 'PREVIEW-MANAGER-%');
INSERT v2.LocalAreas(Id,CityId,Kind,Name,Slug,Enabled) VALUES('$area',@c,2,'Synthetic review privacy area','$slug',1);
INSERT v2.BranchGeoProfiles(BranchId,CityId,AreaId) VALUES('$branch',@c,'$area');
INSERT v2.RegionalManagerScopes(ManagerId,AreaId,GrantedUtc) VALUES(@m,'$area',SYSUTCDATETIME());"
sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -l 8 -Q $sql
if($LASTEXITCODE){throw 'Synthetic role scope failed'}
$r=Api GET "$staff/growth-v2/reports" $manager 200 $null
Need ($r.rows.Count -eq 1 -and $r.rows[0].branchId -eq $branch) 'Regional scope leaked another branch'
function pdfHash($session){
 $pdf=Invoke-WebRequest -Uri "$Base$staff/growth-v2/download/pdf" -WebSession $session -TimeoutSec 35
 Need ($pdf.StatusCode -eq 200 -and $pdf.Content -is [byte[]] -and $pdf.Content.Length -gt 1000) 'No renderer output'
 $asText=[Text.Encoding]::Latin1.GetString($pdf.Content)
 Need ($asText.StartsWith('%PDF-')) 'Not a PDF'
 $state=[regex]::Replace($asText,"D:[0-9]{14}(?:Z|[+-]\d{2}'\d{2}')?",'PDFTIMESTAMP')
 $state=[regex]::Replace($state,'/ID\s*\[\s*<[A-Fa-f0-9]+>\s*<[A-Fa-f0-9]+>\s*\]','/ID [metadata only]')
 [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::Latin1.GetBytes($state)))
}
function sheetXml($session){
 $f=Invoke-WebRequest -Uri "$Base$staff/growth-v2/download/xlsx" -WebSession $session -TimeoutSec 15
 Need ($f.StatusCode -eq 200 -and $f.Content -is [byte[]]) 'No workbook'
 $mem=[IO.MemoryStream]::new([byte[]]$f.Content);$zip=[IO.Compression.ZipArchive]::new($mem)
 try{$reader=[IO.StreamReader]::new($zip.GetEntry('xl/worksheets/sheet1.xml').Open());try{$reader.ReadToEnd()}finally{$reader.Dispose()}}
 finally{$zip.Dispose();$mem.Dispose()}
}
$scopes=@($one,$two,$manager)
$pdfBefore=@($scopes|ForEach-Object {pdfHash $_})
$excelBefore=@($scopes|ForEach-Object {sheetXml $_})
$tag='synthetic-private-'+[guid]::NewGuid().ToString('N')
Api POST "$customer/rating" $client 200 @{bookingId=$receipt.bookingId;stars=4;privateComment=$tag}|Out-Null
$reviews=Api GET "$staff/manager-workspace" $manager 200 $null
Need ($tag -in @($reviews.ratings.privateComment)) 'Marked synthetic comment was not accessible to manager; negative test would be empty'
foreach($owner in $one,$two){Api GET "$staff/manager-workspace" $owner 403 $null|Out-Null}
foreach($entry in $scopes){
 $staffHome=Api GET "$staff/growth-v2" $entry 200 $null
 Need (!(($staffHome|ConvertTo-Json -Depth 20).Contains($tag))) 'Aggregate dashboard leaked private content'
}
$public=Api GET "/api/discovery/preview/growth-v2/venue/$branch" $client 200 $null
Need ($public.stars.count -ge 1 -and !(($public|ConvertTo-Json -Depth 20).Contains($tag))) 'Public surface exposed text or lost aggregate'
$pdfAfter=@($scopes|ForEach-Object {pdfHash $_})
$excelAfter=@($scopes|ForEach-Object {sheetXml $_})
for($i=0;$i -lt $scopes.Count;$i++){
 Need ($pdfAfter[$i] -ceq $pdfBefore[$i]) 'PDF changed after adding private review beyond normalized metadata'
 Need ($excelAfter[$i] -ceq $excelBefore[$i] -and !$excelAfter[$i].Contains($tag)) 'Workbook contents changed after adding private review'
}
'PASS real synthetic visit and private rating marker: allowed manager reviewed text; both owners denied; public showed only aggregate; two owner exports and one regional XLSX/PDF unchanged after adding the note.'
