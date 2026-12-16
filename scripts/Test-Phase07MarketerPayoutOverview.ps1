param([string]$Database)
$ErrorActionPreference='Stop'
if($Database -notmatch '\AKafe2_Demo_[a-f0-9]{12}\z' -or $Database -cne $env:KAFE2_WEB_SANDBOX){throw 'Only named fixture permitted'}
$base='http://127.0.0.1:5202'
$api=$base+'/api/discovery/ops'
function Go($session,$url,$body){
 if($null -eq $body){return Invoke-RestMethod $url -WebSession $session -TimeoutSec 10}
 return Invoke-RestMethod $url -Method POST -WebSession $session -Headers @{Origin=$base} -ContentType 'application/json' -Body ($body|ConvertTo-Json -Compress) -TimeoutSec 10
}
function Check($x,$m){if(!$x){throw $m}}
function Sql($q){
 sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -h -1 -l 8 -Q $q
 if($LASTEXITCODE){throw 'Synthetic fixture SQL failed'}
}
$m=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
$o=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
$c=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
Go $m "$api/signin" @{role='marketer'}|Out-Null
Go $o "$api/signin" @{role='owner'}|Out-Null
$report="$api/growth-v2"
$d=Go $m $report $null
Check ($d.payoutOverview.state -eq 'Disabled' -and !$d.payoutOverview.isBankConnected) 'Disabled rewards appeared payable'
Sql "UPDATE v2.FeatureActivations SET Enabled=1,Revision=1,ChangedUtc=SYSUTCDATETIME(),ChangedByUserId=(SELECT TOP(1)Id FROM dbo.AspNetUsers ORDER BY Id) WHERE Feature=5;"|Out-Null
$d=Go $m $report $null
Check ($d.payoutOverview.state -eq 'NoRecordedAwards' -and !$d.payoutOverview.amounts) 'No award cohort was not empty'
$anchor=(Go $o "$api/dashboard" $null).branches[0].id
$branch=[guid]::Parse($anchor).ToString('D')
$identity=$base+'/api/discovery/preview'
$ch=Go $c "$identity/challenge" @{account=1}
Go $c "$identity/signin" @{account=1;challenge=$ch.challenge;code=$ch.sampleCode}|Out-Null
$offer=(Go $c "$base/api/discovery" $null).offers|Where-Object branchId -eq $branch|Select-Object -First 1
$grid=Go $c "$base/api/discovery/branch/$($branch)?offerId=$($offer.offerId)&party=2" $null
Check ($grid.preview -and $grid.slots.Count -gt 3) 'Need synthetic slot'
$order=Go $c "$identity/purchase" @{requestId=[guid]::NewGuid();branchId=$branch;offerId=$offer.offerId;startsUtc=$grid.slots[3].startsUtc;party=2}
Check $order.sample 'Fixture must be synthetic'
$booking=[guid]::Parse($order.bookingId).ToString('D')
Sql "
DECLARE @p uniqueidentifier=NEWID(),@m uniqueidentifier=(SELECT Id FROM dbo.AspNetUsers WHERE UserName LIKE 'PREVIEW-MARKETER-%'),
        @o uniqueidentifier=(SELECT Id FROM dbo.AspNetUsers WHERE UserName LIKE 'PREVIEW-OWNER-%'),
        @pm uniqueidentifier=NEWID(),@po uniqueidentifier=NEWID(),@when datetimeoffset=SYSUTCDATETIME(),
        @purchase uniqueidentifier=(SELECT Id FROM dbo.Purchases WHERE BookingId='$booking');
INSERT v2.RewardPrograms(Id,Code,Kind,BranchId,Enabled) VALUES(@p,'payout-view-only',5,NULL,1);
INSERT v2.MarketerRewardPeriods(Id,ProgramId,BranchId,MarketerId,Revision,FirstSaleAwardRial,CommissionShareBasisPoints,EffectiveFromUtc,EffectiveUntilUtc)
 VALUES(@pm,@p,'$branch',@m,1,15000,400,DATEADD(day,-1,@when),DATEADD(day,30,@when)),
       (@po,@p,'$branch',@o,1,9000000,400,DATEADD(day,-1,@when),DATEADD(day,30,@when));
INSERT v2.MarketerRewardEvents(Id,ProgramId,PeriodId,BeneficiaryId,PurchaseId,EventKey,AwardKind,GrantedRial,RecordedUtc)
 VALUES(NEWID(),@p,@pm,@m,@purchase,'payout-view-first',1,15000,@when),
       (NEWID(),@p,@pm,@m,@purchase,'payout-view-share',2,4000,@when),
       (NEWID(),@p,@po,@o,@purchase,'payout-view-foreign',1,9000000,@when);"|Out-Null
$d=Go $m $report $null
$x=$d.payoutOverview
Check ($x.state -eq 'RecordedUnverified' -and !$x.isBankConnected -and $null -eq $x.verifiedPaidRial) 'Recorded reward reported as paid'
Check ($x.amounts.Count -eq 2 -and ($x.amounts|Where-Object kind -eq 1).recordedRial -eq 15000 -and ($x.amounts|Where-Object kind -eq 2).recordedRial -eq 4000) 'Kinds blended or foreign reward leaked'
Check (!$x.amounts[0].PSObject.Properties['purchaseId'] -and !$x.amounts[0].PSObject.Properties['beneficiaryId']) 'Private identifiers exposed'
Check (!$((Go $o $report $null).PSObject.Properties['payoutOverview'])) 'Owner obtained marketer balances'
'PASS separation of fixed and ongoing synthetic awards, disabled vs empty vs recorded/unverified, other beneficiary excluded and no bank/paid claim.'
