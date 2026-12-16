[CmdletBinding()]
param([Parameter(Mandatory)][ValidatePattern('^Kafe2_Demo_[a-f0-9]{12}$')][string]$Database)
$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
& ./scripts/Confirm-PhaseGate.ps1 -Phase 4
$initial=(& ./scripts/Get-Phase05V1Fingerprint.ps1 -Database $Database)-join ';'
$prior=$env:KAFE2_V2_LOCALDB
$env:KAFE2_V2_LOCALDB=$Database
try {
 & dotnet tool run dotnet-ef database update --project src/Kafe2.Infrastructure --startup-project src/Kafe2.Infrastructure --context KafeGrowthDbContext
 if($LASTEXITCODE -ne 0){throw 'Isolated V2 schema update failed'}
 $queries=@(
'SET NOCOUNT ON;'
'SET XACT_ABORT OFF;'
'BEGIN TRY'
' BEGIN TRAN;'
' DECLARE @cust uniqueidentifier=(SELECT TOP(1) PayerId FROM dbo.Purchases ORDER BY Id),'
'         @purchase uniqueidentifier=(SELECT TOP(1) Id FROM dbo.Purchases ORDER BY Id),'
'         @p uniqueidentifier=NEWID(), @policy uniqueidentifier=NEWID(), @credit uniqueidentifier=NEWID(),'
'         @moment datetimeoffset=''2026-12-14T08:30:00+00:00'';'
' IF @cust IS NULL OR @purchase IS NULL THROW 51100,''Expected existing synthetic V1 identity and purchase'',1;'
' INSERT v2.RewardPrograms(Id,Code,Kind,BranchId,Enabled) VALUES(@p,''fixture-audit'',1,NULL,0);'
' BEGIN TRY'
'  INSERT v2.RewardPolicyVersions(Id,ProgramId,Revision,FundingSource,FixedAwardRial,AwardBasisPoints,MinimumOrderRial,EffectiveFromUtc)'
'  VALUES(NEWID(),@p,1,1,NULL,NULL,0,@moment);'
'  THROW 51101,''A policy without amount and rate was accepted'',1;'
' END TRY BEGIN CATCH IF ERROR_NUMBER()<>547 THROW; END CATCH;'
' INSERT v2.RewardPolicyVersions(Id,ProgramId,Revision,FundingSource,FixedAwardRial,MinimumOrderRial,EffectiveFromUtc)'
' VALUES(@policy,@p,1,1,100000,0,@moment);'
' INSERT v2.RewardPointMovements(Id,ProgramId,PolicyId,BeneficiaryId,PurchaseId,EventKey,Kind,Points,RecordedUtc)'
' VALUES(NEWID(),@p,@policy,@cust,@purchase,''fixture:finalized'',1,5,@moment);'
' BEGIN TRY'
'  INSERT v2.RewardPointMovements(Id,ProgramId,PolicyId,BeneficiaryId,PurchaseId,EventKey,Kind,Points,RecordedUtc)'
'  VALUES(NEWID(),@p,@policy,@cust,@purchase,''fixture:finalized'',1,5,@moment);'
'  THROW 51102,''A repeated reward was accepted'',1;'
' END TRY BEGIN CATCH IF ERROR_NUMBER() NOT IN(2601,2627) THROW; END CATCH;'
' INSERT v2.GiftCredits(Id,ProgramId,PolicyId,BeneficiaryId,PurchaseId,EventKey,FundingSource,IssuedRial,AvailableRial,IssuedUtc,ExpiresUtc)'
' VALUES(@credit,@p,@policy,@cust,@purchase,''fixture:gift'',1,100000,100000,@moment,DATEADD(day,1,@moment));'
' BEGIN TRY'
'  UPDATE v2.GiftCredits SET AvailableRial=-1 WHERE Id=@credit;'
'  THROW 51103,''Gift went below zero'',1;'
' END TRY BEGIN CATCH IF ERROR_NUMBER()<>547 THROW; END CATCH;'
' BEGIN TRY'
'  INSERT v2.GiftCredits(Id,ProgramId,PolicyId,BeneficiaryId,EventKey,FundingSource,IssuedRial,AvailableRial,IssuedUtc)'
'  VALUES(NEWID(),@p,@policy,NEWID(),''fixture:foreignid'',1,100000,100000,@moment);'
'  THROW 51104,''A gift referenced a missing V1 customer'',1;'
' END TRY BEGIN CATCH IF ERROR_NUMBER()<>547 THROW; END CATCH;'
' INSERT v2.GiftCreditMovements(Id,CreditId,EventKey,Kind,AmountRial,RecordedUtc)'
' VALUES(NEWID(),@credit,''fixture:expire'',2,100000,DATEADD(day,1,@moment));'
' UPDATE v2.GiftCredits SET AvailableRial=0 WHERE Id=@credit;'
' IF NOT EXISTS(SELECT 1 FROM v2.GiftCredits WHERE Id=@credit AND AvailableRial=0 AND IssuedRial=100000)'
'  THROW 51105,''Gift face amount or available amount changed unexpectedly'',1;'
' IF NOT EXISTS(SELECT 1 FROM v2.FeatureActivations WHERE Feature=3 AND Enabled=0)'
'  THROW 51106,''Birthday flag unexpectedly active'',1;'
' ROLLBACK TRAN;'
' SELECT ''PASS: duplicate reward, missing award amount, out-of-range balance and unknown customer rejected; gift expiry remains independent from V1 cash.'';'
'END TRY'
'BEGIN CATCH'
' IF @@TRANCOUNT>0 ROLLBACK TRAN;'
' THROW;'
'END CATCH;'
 )
 & sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -l 8 -Q ($queries -join [Environment]::NewLine)
 if($LASTEXITCODE -ne 0){throw 'Reward DB assertions failed'}
 if(((& ./scripts/Get-Phase05V1Fingerprint.ps1 -Database $Database)-join ';') -ne $initial){throw 'V1 changed during reward schema rollout'}
 'PASS: V1 snapshot unchanged after reward migrations and rolled-back synthetic reward tests.'
} finally {$env:KAFE2_V2_LOCALDB=$prior}
