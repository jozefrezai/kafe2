[CmdletBinding()]
param([Parameter(Mandatory)][ValidatePattern('^Kafe2_Demo_[a-f0-9]{12}$')][string]$Database)
$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
& ./scripts/Confirm-PhaseGate.ps1 -Phase 4
$initial=(& ./scripts/Get-Phase05V1Fingerprint.ps1 -Database $Database)-join ';'
$prior=$env:KAFE2_V2_LOCALDB
$env:KAFE2_V2_LOCALDB=$Database
try {
 & dotnet tool run dotnet-ef migrations has-pending-model-changes --project src/Kafe2.Infrastructure --startup-project src/Kafe2.Infrastructure --context KafeGrowthDbContext
 if($LASTEXITCODE -ne 0){throw 'V2 schema snapshot is stale'}
 & dotnet tool run dotnet-ef database update --project src/Kafe2.Infrastructure --startup-project src/Kafe2.Infrastructure --context KafeGrowthDbContext --no-build
 if($LASTEXITCODE -ne 0){throw 'Isolated V2 schema update failed'}
 $queries=@(
'SET NOCOUNT ON;'
'SET XACT_ABORT OFF;'
'BEGIN TRY'
' BEGIN TRAN;'
' DECLARE @from uniqueidentifier=(SELECT TOP(1) PayerId FROM dbo.Purchases ORDER BY Id),'
'         @to uniqueidentifier,@branch uniqueidentifier=(SELECT TOP(1) BranchId FROM dbo.Purchases ORDER BY Id),'
'         @purchase uniqueidentifier=(SELECT TOP(1) Id FROM dbo.Purchases ORDER BY Id),'
'         @program uniqueidentifier=NEWID(),@marketer uniqueidentifier=NEWID(),@code uniqueidentifier=NEWID(),'
'         @period uniqueidentifier=NEWID(),@moment datetimeoffset=''2026-12-14T08:30:00+00:00'';'
' SELECT TOP(1) @to=Id FROM dbo.AspNetUsers WHERE Id<>@from ORDER BY Id;'
' INSERT v2.RewardPrograms(Id,Code,Kind,BranchId,Enabled) VALUES(@program,''fixture-referral'',4,NULL,0),(@marketer,''fixture-marketer'',5,NULL,0);'
' INSERT v2.ReferralCodes(Id,ProgramId,ReferrerId,Code,LinkTokenDigest,QrTokenDigest,CreatedUtc)'
' VALUES(@code,@program,@from,''FIXTURE-REF'',REPLICATE(''A'',64),REPLICATE(''B'',64),@moment);'
' BEGIN TRY'
'  INSERT v2.ReferralAttributions(Id,ProgramId,CodeId,ReferrerId,RecipientId,Channel,AttributedUtc)'
'  VALUES(NEWID(),@program,@code,@from,@from,3,@moment);'
'  THROW 51201,''Self referral accepted'',1;'
' END TRY BEGIN CATCH IF ERROR_NUMBER()<>547 THROW; END CATCH;'
' INSERT v2.ReferralAttributions(Id,ProgramId,CodeId,ReferrerId,RecipientId,Channel,AttributedUtc)'
' VALUES(NEWID(),@program,@code,@from,@to,3,@moment);'
' BEGIN TRY'
'  INSERT v2.ReferralAttributions(Id,ProgramId,CodeId,ReferrerId,RecipientId,Channel,AttributedUtc)'
'  VALUES(NEWID(),@program,@code,@from,@to,2,@moment);'
'  THROW 51202,''Repeated attribution accepted'',1;'
' END TRY BEGIN CATCH IF ERROR_NUMBER() NOT IN(2601,2627) THROW; END CATCH;'
' INSERT v2.MarketerRewardPeriods(Id,ProgramId,BranchId,MarketerId,Revision,FirstSaleAwardRial,CommissionShareBasisPoints,EffectiveFromUtc,EffectiveUntilUtc)'
' VALUES(@period,@marketer,@branch,@from,1,100000,1200,@moment,DATEADD(day,30,@moment));'
' INSERT v2.MarketerRewardEvents(Id,ProgramId,PeriodId,BeneficiaryId,PurchaseId,EventKey,AwardKind,GrantedRial,RecordedUtc)'
' VALUES(NEWID(),@marketer,@period,@from,@purchase,''fixture:award:first-sale'',1,100000,@moment);'
' BEGIN TRY'
'  INSERT v2.MarketerRewardEvents(Id,ProgramId,PeriodId,BeneficiaryId,PurchaseId,EventKey,AwardKind,GrantedRial,RecordedUtc)'
'  VALUES(NEWID(),@marketer,@period,@from,@purchase,''fixture:award:first-sale'',2,100000,@moment);'
'  THROW 51203,''Renaming award type bypassed idempotency'',1;'
' END TRY BEGIN CATCH IF ERROR_NUMBER() NOT IN(2601,2627) THROW; END CATCH;'
' ROLLBACK TRAN;'
' SELECT ''PASS: self-referral and duplicate attribution rejected; explicit program, event and beneficiary identity cannot be bypassed by changing the award type.'';'
'END TRY'
'BEGIN CATCH'
' IF @@TRANCOUNT>0 ROLLBACK TRAN;'
' THROW;'
'END CATCH;'
 )
 & sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -l 8 -Q ($queries -join [Environment]::NewLine)
 if($LASTEXITCODE -ne 0){throw 'Referral DB assertions failed'}
 if(((& ./scripts/Get-Phase05V1Fingerprint.ps1 -Database $Database)-join ';') -ne $initial){throw 'V1 changed during referral schema rollout'}
 'PASS: V1 snapshot unchanged after referral schema upgrade and rolled-back synthetic assertions.'
} finally {$env:KAFE2_V2_LOCALDB=$prior}
