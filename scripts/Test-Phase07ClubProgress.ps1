param([string]$Database,[switch]$KeepFixtureForBrowser)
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
$f=Api POST "$staff/owner-invoice" $s.Owner 200 @{requestId=[guid]::NewGuid();purchaseId=$b.purchaseId;consumedRial=1800000}
$ok=Api POST "$customer/invoice" $client 200 @{purchaseId=$b.purchaseId;invoiceId=$f.invoiceId;accept=$true}
Need ($ok.status -eq 'Recorded') 'Synthetic invoice not accepted'
function Sql([string]$query){
 $value=sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -h -1 -l 8 -Q ("SET NOCOUNT ON; "+$query)
 if($LASTEXITCODE){throw 'Isolated SQL fixture failed'}
 @($value|Where-Object {$_.Trim()})
}
$c=[guid]::Parse(@(Sql "SELECT CustomerId FROM dbo.Bookings WHERE Id='$($receipt.bookingId)';")[0]).ToString('D')
$actor=[guid]::Parse(@(Sql "SELECT TOP(1) u.Id FROM dbo.AspNetUsers u WHERE u.UserName LIKE 'PREVIEW-OWNER-%';")[0]).ToString('D')
$active=@(Sql "SELECT COUNT(*) FROM dbo.PurchaseInvoices WHERE PurchaseId='$($b.purchaseId)' AND State=2 AND FinalizedAtUtc IS NOT NULL;")[0]
Need ($active -eq '1') 'Synthetic finance must be closed before goal progress is asserted'
$env:KAFE2_TRIGGER_DATABASE=$Database
dotnet artifacts/phase03-sandbox-trigger/Kafe2.SandboxTrigger.dll --settlement $f.invoiceId | Out-Null
if($LASTEXITCODE){throw 'Sandbox invoice close failed'}
$closed=@(Sql "SELECT CONVERT(varchar(40),MAX(OccurredUtc),127) FROM dbo.OutboxEvents WHERE EventKey=CONCAT('order-finance-closed:',LOWER(REPLACE('$($f.invoiceId)','-','')));")[0]
Need ($closed -and $closed -notmatch 'NULL') 'Sandbox invoice close not published'
Sql @"
DECLARE @g uniqueidentifier=NEWID(),@gp uniqueidentifier=NEWID(),@p uniqueidentifier=NEWID(),@bp uniqueidentifier=NEWID(),@live uniqueidentifier=NEWID(),@old uniqueidentifier=NEWID();
DECLARE @from datetimeoffset='2026-12-13T00:00:00+00:00',@until datetimeoffset=DATEADD(day,7,SYSUTCDATETIME());
UPDATE v2.FeatureActivations SET Enabled=1,Revision=1,ChangedUtc=@from,ChangedByUserId='$actor' WHERE Feature IN (1,2);
INSERT v2.RewardPrograms(Id,Code,Kind,BranchId,Enabled) VALUES(@g,'SYNTHETIC-GLOBAL',1,NULL,1),(@p,'SYNTHETIC-BRANCH',2,'$branch',1);
INSERT v2.RewardPolicyVersions(Id,ProgramId,Revision,FundingSource,FixedAwardRial,MinimumOrderRial,GiftLifetimeDays,EffectiveFromUtc,EffectiveUntilUtc)
 VALUES(@gp,@g,1,1,20000,900000,7,@from,@until),(@bp,@p,1,2,10000,0,7,@from,@until);
INSERT v2.BranchClubMilestoneSettings(PolicyId,ProgramId,Kind,VisitTarget,SpendRial,IdleDays,PeriodFromUtc,PeriodUntilUtc,CreatedById)
 VALUES(@bp,@p,1,3,0,0,@from,@until,'$actor');
INSERT v2.GiftCredits(Id,ProgramId,PolicyId,BeneficiaryId,EventKey,FundingSource,IssuedRial,AvailableRial,IssuedUtc,ExpiresUtc)
 VALUES(@live,@g,@gp,'$c','synthetic-gift-active',1,20000,20000,DATEADD(hour,-20,SYSUTCDATETIME()),@until),
 (@old,@g,@gp,'$c','synthetic-gift-expired',1,10000,0,DATEADD(day,-2,SYSUTCDATETIME()),DATEADD(day,-1,SYSUTCDATETIME()));
INSERT v2.GiftCreditMovements(Id,CreditId,EventKey,Kind,AmountRial,RecordedUtc)
 VALUES(NEWID(),@old,'synthetic-expiry-movement',2,10000,DATEADD(day,-1,SYSUTCDATETIME()));
"@|Out-Null
$actual=Api GET "$customer/growth-v2" $client 200 $null
Need ($actual.branchGoals.Count -eq 1 -and $actual.branchGoals[0].visits -eq 1 -and $actual.branchGoals[0].visitTarget -eq 3) 'Incorrect attested branch goal'
Need ($actual.globalRules.Count -eq 1 -and $actual.globalRules[0].minimumOrderRial -eq 900000) 'Global terms missing'
Need (@($actual.gifts|Where-Object expired).Count -eq 1 -and @($actual.gifts|Where-Object {!$_.expired}).Count -eq 1 -and $actual.history.Count -eq 1) 'Gift expiry or movement is missing'
$second=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
$otp=Api POST "$customer/challenge" $second 200 @{account=2}
Api POST "$customer/signin" $second 200 @{account=2;challenge=$otp.challenge;code=$otp.sampleCode}|Out-Null
$private=Api GET "$customer/growth-v2" $second 200 $null
Need ($private.branchGoals[0].visits -eq 0 -and !$private.gifts -and !$private.history) 'Another customer saw progress or gifts'
'PASS: one confirmed visit counted against a real configured target of three; global award shown as a rule; active and expired gift and movement shown to the correct customer only.'
