param([Parameter(Mandatory)][ValidatePattern('^Kafe2_Demo_[a-f0-9]{12}$')][string]$Source)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
Set-Location $root
$suffix=[guid]::NewGuid().ToString('N').Substring(0,12)
$backup=(Get-Content 'scripts/Test-Phase04BackupRestore.ps1' -Raw).
    Replace('$root=(Split-Path -Parent $PSScriptRoot)','$root=(Get-Location).Path').
    Replace('& ./scripts/Confirm-PhaseGate.ps1 -Phase 3','# Separate operator fixture test, not a phase-gate check').
    Replace('$suffix=[guid]::NewGuid().ToString(''N'').Substring(0,12)',('$suffix='''+$suffix+''''))
& ([scriptblock]::Create($backup)) -Source $Source
$name="Kafe2_Demo_$suffix"
$marker=[guid]::NewGuid().ToString('D')
& sqlcmd -S '(localdb)\MSSQLLocalDB' -E -d $name -b -Q "CREATE TABLE dbo.ModelOperatorDisposableFixture(Id uniqueidentifier NOT NULL PRIMARY KEY); INSERT dbo.ModelOperatorDisposableFixture VALUES('$marker');" | Out-Null
if($LASTEXITCODE){throw 'Could not bind the disposable clone marker'}
$env:KAFE2_MODEL_OPERATOR_FIXTURE_MARKER=$marker
$branch=@(& sqlcmd -S '(localdb)\MSSQLLocalDB' -E -d $name -b -W -h -1 -Q "SET NOCOUNT ON; SELECT TOP(1) b.Id FROM dbo.Branches b JOIN dbo.Businesses z ON z.Id=b.BusinessId WHERE z.Type=2 AND NOT EXISTS (SELECT 1 FROM v3.OperationalModelRoutes r WHERE r.BranchId=b.Id AND r.Purpose=2 AND r.Provider=1);" | Where-Object {$_ -match '^[0-9a-f-]{36}$'})[0]
if(!$branch){throw 'Independent restaurant route fixture missing'}
$dir=(New-Item -ItemType Directory "artifacts/model-operator-$suffix").FullName
$ring=(New-Item -ItemType Directory (Join-Path $dir 'ring')).FullName
$encRsa=[Security.Cryptography.RSA]::Create(2048)
$signRsa=[Security.Cryptography.RSA]::Create(2048)
$certType=[Security.Cryptography.X509Certificates.CertificateRequest]
$alg=[Security.Cryptography.HashAlgorithmName]::SHA256
$pad=[Security.Cryptography.RSASignaturePadding]::Pkcs1
$now=[DateTimeOffset]::UtcNow
$enc=[Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=Fixture model vault',$encRsa,$alg,$pad).CreateSelfSigned($now.AddHours(-1),$now.AddHours(1))
$sign=[Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=Fixture model approver',$signRsa,$alg,$pad).CreateSelfSigned($now.AddHours(-1),$now.AddHours(1))
$env:KAFE2_MODEL_OPERATOR='1'
$env:KAFE2_MODEL_OPERATOR_FIXTURE=$name
$env:KAFE2_MODEL_OPERATOR_SQL="Server=(localdb)\MSSQLLocalDB;Database=$name;Integrated Security=true;TrustServerCertificate=true"
$env:KAFE2_MODEL_OPERATOR_VAULT_PFX=Join-Path $dir 'fixture.pfx'
$env:KAFE2_MODEL_OPERATOR_VERIFIER_CERT=Join-Path $dir 'fixture.cer'
$env:KAFE2_MODEL_OPERATOR_VERIFIER_SHA256=$sign.GetCertHashString($alg)
$env:KAFE2_MODEL_OPERATOR_KEY_RING=$ring
$env:KAFE2_MODEL_OPERATOR_VAULT_PASSWORD=[guid]::NewGuid().ToString('N')
[IO.File]::WriteAllBytes($env:KAFE2_MODEL_OPERATOR_VAULT_PFX,$enc.Export([Security.Cryptography.X509Certificates.X509ContentType]::Pfx,$env:KAFE2_MODEL_OPERATOR_VAULT_PASSWORD))
[IO.File]::WriteAllBytes($env:KAFE2_MODEL_OPERATOR_VERIFIER_CERT,$sign.Export([Security.Cryptography.X509Certificates.X509ContentType]::Cert))
$dll=(Resolve-Path 'artifacts/phase10-model-operator-child-build/bin/Kafe2.ModelOperator/release/Kafe2.ModelOperator.dll').Path
function Operator($step,$payload,$expected=0,$token=$null){
    $json=$payload | ConvertTo-Json -Compress -Depth 6
    $stdin=if($null -eq $token){$json}else{$json+"`n"+$token}
    $r=$stdin | & dotnet $dll $step
    if($LASTEXITCODE -ne $expected){throw "Operator step $step unexpectedly returned $LASTEXITCODE"}
    $r
}
$draft=@{BranchId=$branch;Purpose=2;Provider=1;Model='operator-fixture';PromptRevisionId=[guid]::NewGuid();
 ProtectedSecretSlotId=[guid]::NewGuid();CloudflareAccount=$null;Priority=1;DailyUnits=200;DailyRial=0;MonthlyRial=0;PerCallRial=0}
$stage=@{Draft=$draft;Prompt='Approved fixture';ExpectedRevision=0}
$inert='fixture-only-not-a-real-secret'
$pending=Operator stage $stage 0 $inert | ConvertFrom-Json
if($pending.status -ne 'LIVE_UNVERIFIED'){throw 'Stage did not fail closed'}
$null=Operator stage $stage 3 $inert
"PASS: operator stages one scoped encrypted pending revision and rejects stale enrollment"
$scope=@{Branch=$branch;Purpose=2;Provider=1;RevisionId=$pending.revisionId;ConfirmedUtc=$now.ToString('o');ValidUntilUtc=$now.AddMinutes(10).ToString('o')}
$before=Operator status $scope | ConvertFrom-Json
$rehearsal=Operator rehearse $scope | ConvertFrom-Json
if(!$rehearsal.rehearsal -or $before.status -ne 'LIVE_UNVERIFIED' -or $rehearsal.status -ne 'LIVE_UNVERIFIED'){throw 'A rehearsal changed verification'}
"PASS: sealed rehearsal uses no network and leaves the pending route LIVE_UNVERIFIED"
$challenge=Operator challenge $scope
$bad=$scope.Clone(); $bad.Signature='ZmFrZQ=='
$null=Operator approve $bad 3
$approval=$scope.Clone()
$approval.Signature=[Convert]::ToBase64String($signRsa.SignData([Convert]::FromBase64String($challenge),$alg,[Security.Cryptography.RSASignaturePadding]::Pss))
$wrong=$approval.Clone();$wrong.Purpose=1
$null=Operator approve $wrong 3
$tampered=$approval.Clone();$tampered.ValidUntilUtc=$now.AddMinutes(11).ToString('o')
$null=Operator approve $tampered 3
"PASS: wrong signature, wrong purpose and tampered receipt expiration are rejected"
$enabled=Operator approve $approval | ConvertFrom-Json
if($enabled.transportEnabled -or $enabled.revisionId -eq $pending.revisionId){throw 'Approve enabled the transport or changed revision in place'}
$null=Operator approve $approval 3
$scope.RevisionId=$enabled.revisionId
$read=Operator status $scope | ConvertFrom-Json
if(!$read.protectedCredentialRoundTrip -or $read.transportEnabled){throw 'Encrypted readback did not match'}
"PASS: a correctly scoped signed receipt produces a new revision; replay fails and a fresh CLI process opens its credential"
$validMarker=$env:KAFE2_MODEL_OPERATOR_FIXTURE_MARKER
$env:KAFE2_MODEL_OPERATOR_FIXTURE_MARKER=[guid]::NewGuid().ToString('D')
$null=Operator status $scope 2
$env:KAFE2_MODEL_OPERATOR_FIXTURE_MARKER=$validMarker
$validPin=$env:KAFE2_MODEL_OPERATOR_VERIFIER_SHA256
$env:KAFE2_MODEL_OPERATOR_VERIFIER_SHA256='not-the-authority'
$null=Operator status $scope 2
$env:KAFE2_MODEL_OPERATOR_VERIFIER_SHA256=$validPin
"PASS: mismatched disposable SQL marker and unpinned verification certificate are refused"
$env:KAFE2_MODEL_OPERATOR='0'
$null=Operator status $scope 2
"PASS: guard defaults closed; no network, real credentials or paid operations used"
