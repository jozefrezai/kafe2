[CmdletBinding(DefaultParameterSetName='Run')]
param(
 [Parameter(Mandatory)][ValidatePattern('^Kafe2_Demo_[a-f0-9]{12}$')][string]$Database,
 [Parameter(Mandatory,ParameterSetName='Run')][switch]$VerifyIsolatedBackup,
 [Parameter(Mandatory,ParameterSetName='Failure')][switch]$SimulateFailure,
 [DateTimeOffset]$SyntheticNowUtc=[DateTimeOffset]::UtcNow
)
$ErrorActionPreference='Stop'
if(!$IsWindows -or $env:KAFE2_WEB_GROWTH_PREVIEW -ne 'isolated' -or
   $Database -cne $env:KAFE2_WEB_SANDBOX -or $Database -cne $env:KAFE2_DEMO_DATABASE){
    throw 'Only the current explicitly named disposable LocalDB preview is allowed.'
}
if($SyntheticNowUtc.Offset -ne [TimeSpan]::Zero -or $SyntheticNowUtc -gt [DateTimeOffset]::UtcNow){throw 'Use a non-future UTC preview clock.'}
$root=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
Set-Location -LiteralPath $root
$dir=$root
foreach($part in 'artifacts','V2-maintenance',$Database){
    $dir=Join-Path $dir $part
    if(!(Test-Path -LiteralPath $dir)){[void](New-Item -ItemType Directory -Path $dir)}
    $info=Get-Item -LiteralPath $dir -Force
    if(!$info.PSIsContainer -or ($info.Attributes -band [IO.FileAttributes]::ReparsePoint)){
        throw 'Backup preview destination is not a local protected directory.'
    }
}
foreach($leaf in 'last-verified.json','last-failure.json','preview-attempt.lock'){
    $p=Join-Path $dir $leaf
    if(Test-Path -LiteralPath $p){
        $e=Get-Item -LiteralPath $p -Force
        if($e.PSIsContainer -or ($e.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Invalid preview evidence file.'}
    }
}
$lock=[IO.File]::Open((Join-Path $dir 'preview-attempt.lock'),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
function SaveFailure([string]$kind){
    $end=Join-Path $dir 'last-failure.json'
    if(Test-Path -LiteralPath $end){
        $prior=Get-Content -LiteralPath $end -Raw|ConvertFrom-Json
        if([datetimeoffset]$prior.FailedUtc -gt $SyntheticNowUtc){throw 'Test clock precedes the last failure.'}
    }
    $temp=Join-Path $dir ('test-failed-'+[guid]::NewGuid().ToString('N')+'.tmp')
    $record=[ordered]@{Version=1;Preview=$true;FailedUtc=$SyntheticNowUtc.ToString('o');Kind=$kind}
    [IO.File]::WriteAllText($temp,($record|ConvertTo-Json -Compress),[Text.UTF8Encoding]::new($false))
    [IO.File]::Move($temp,$end,$true)
}
try{
    $verified=Join-Path $dir 'last-verified.json'
    $last=$null; $previousBytes=$null
    if(Test-Path -LiteralPath $verified){
       if((Get-Item -LiteralPath $verified).Length -gt 8192){throw 'The previous preview result is not a suitable marker.'}
       $previousBytes=[IO.File]::ReadAllBytes($verified)
       $snapshot=[Text.Encoding]::UTF8.GetString($previousBytes).TrimStart([char]0xfeff)|ConvertFrom-Json
       $last=[datetimeoffset]$snapshot.VerifiedUtc
       if($last -gt $SyntheticNowUtc){throw 'Test clock precedes the last verified backup.'}
    }
    if($SimulateFailure){
       SaveFailure 'SimulatedFailure'
       'PASS synthetic failure evidence saved without executing a backup. Prior verified evidence was preserved.'
       return
    }
    $query="SET NOCOUNT ON; SELECT ISNULL((SELECT TOP(1) CadenceHours FROM v2.BackupPlanPreview ORDER BY Revision DESC),24);"
    $hours=(& sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -h -1 -l 8 -Q $query|Where-Object {$_.Trim()}) -join ''
    if($LASTEXITCODE -or $hours -notin @('24','48','72','168')){throw 'The preview backup plan is unavailable.'}
    if($null -ne $last -and $SyntheticNowUtc -lt $last.AddHours([int]$hours)){
       'PASS backup is not due according to the saved preview plan. No backup executed.'
       return
    }
    try{
       & ./scripts/Invoke-Phase06LocalBackupMaintenance.ps1 -Database $Database -SyntheticNowUtc $SyntheticNowUtc
       $success=Get-Content -LiteralPath $verified -Raw|ConvertFrom-Json
       if([datetimeoffset]$success.VerifiedUtc -ne $SyntheticNowUtc){throw 'No new verified result was produced.'}
    }catch{
       if($null -ne $previousBytes){
          $keep=Join-Path $dir ('previous-'+[guid]::NewGuid().ToString('N')+'.tmp')
          [IO.File]::WriteAllBytes($keep,$previousBytes)
          [IO.File]::Move($keep,$verified,$true)
       }
       SaveFailure 'BackupVerificationFailed'
       throw 'The isolated backup or restore verification failed. Prior verified evidence was preserved if available.'
    }
}finally{$lock.Dispose()}
