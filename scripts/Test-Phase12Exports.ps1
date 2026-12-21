
$ErrorActionPreference='Stop'
$root=(Get-Location).Path
$out=Join-Path $root 'artifacts/phase12-export-proof'
[void](New-Item $out -ItemType Directory -Force)
$baseline=Get-Content artifacts/V3-web-baseline.json -Raw|ConvertFrom-Json
$bundle=(Resolve-Path -LiteralPath 'artifacts/V3/web').Path
foreach($file in 'Test-Phase07RegionalExports.ps1','Test-Phase07PrivateReviewExports.ps1'){
 $port=@(5192,5193,5194,5195,5196,5197,5200) | Where-Object {-not (Get-NetTCPConnection -LocalPort $_ -State Listen -ErrorAction SilentlyContinue)} | Select-Object -First 1
 if(!$port){throw 'Isolated port busy'}
 $suffix=[Guid]::NewGuid().ToString('N').Substring(0,12)
 $name="Kafe2_Demo_$suffix"
 if($name -cnotmatch '^Kafe2_Demo_[a-f0-9]{12}$' -or $name -in @($baseline.Fixture,$baseline.Source)){throw 'Invalid disposable DB'}
 $copy=(Get-Content ./scripts/Test-Phase04BackupRestore.ps1 -Raw).Replace('$root=(Split-Path -Parent $PSScriptRoot)','$root=(Get-Location).Path').Replace('$suffix=[guid]::NewGuid().ToString(''N'').Substring(0,12)',('$suffix='''+$suffix+''''))
 & ([scriptblock]::Create($copy)) -Source $baseline.Fixture *> (Join-Path $out "restore-$file.log")
 if(!(Select-String -Quiet -SimpleMatch 'synthetic LocalDB backup verified and restored to a separate database' (Join-Path $out "restore-$file.log"))){throw 'Restore not proven'}

 if($file -eq 'Test-Phase07PrivateReviewExports.ps1'){
    # The fixture has two cities; this privacy comparison needs both owners and the
    # regional manager to export in the same city. Change only this disposable copy.
    $fixtureSql=@'
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF DB_NAME() NOT LIKE 'Kafe2[_]Demo[_]%' THROW 51000,'Disposable database required',1;
IF (SELECT COUNT(*) FROM dbo.Branches b JOIN dbo.Businesses z ON z.Id=b.BusinessId WHERE z.Type=1)<>1
 OR (SELECT COUNT(*) FROM dbo.Branches b JOIN dbo.Businesses z ON z.Id=b.BusinessId WHERE z.Type=2)<>1
 THROW 51001,'Expected two fixture branches',1;
DECLARE @home uniqueidentifier=(SELECT b.CityId FROM dbo.Branches b JOIN dbo.Businesses z ON z.Id=b.BusinessId WHERE z.Type=1);
UPDATE b SET CityId=@home FROM dbo.Branches b JOIN dbo.Businesses z ON z.Id=b.BusinessId WHERE z.Type=2;
'@
    & sqlcmd -S '(localdb)\MSSQLLocalDB' -E -d $name -b -W -Q $fixtureSql
    if($LASTEXITCODE){throw 'Private export fixture configuration failed'}
 }
 $start=[Diagnostics.ProcessStartInfo]::new((Get-Command dotnet -CommandType Application).Source)
 $start.UseShellExecute=$false
 $start.CreateNoWindow=$true
 $start.WorkingDirectory=$bundle
 $start.ArgumentList.Add((Join-Path $bundle 'Kafe2.Web.dll'))
 foreach($key in @($start.EnvironmentVariables.Keys)){if($key -match '^(KAFE2_|ConnectionStrings__|ASPNETCORE_|DOTNET_)'){$start.EnvironmentVariables.Remove([string]$key)}}
 $start.EnvironmentVariables['KAFE2_WEB_SANDBOX']=$name
 $start.EnvironmentVariables['KAFE2_WEB_PREVIEW_PORT']=[string]$port
 $start.EnvironmentVariables['KAFE2_WEB_GROWTH_PREVIEW']='isolated'
 $start.EnvironmentVariables['ASPNETCORE_ENVIRONMENT']='Development'
 $start.EnvironmentVariables['Logging__LogLevel__Default']='Error'
 $start.RedirectStandardOutput=$true
 $start.RedirectStandardError=$true
 $process=[Diagnostics.Process]::Start($start)
 $process.BeginOutputReadLine();$process.BeginErrorReadLine()
 $prev=$env:KAFE2_WEB_SANDBOX
 try{
    $listener=$null
    for($i=0;$i -lt 100;$i++){
        if($process.HasExited){throw "Isolated site exited ($($process.ExitCode))."}
        $listener=Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue|Where-Object {$_.LocalAddress -eq '127.0.0.1' -and $_.OwningProcess -eq $process.Id}
        if($listener){break}
        Start-Sleep -Milliseconds 150
    }
    if(!$listener){throw 'Isolated loopback listener must belong to this runner.'}
    $source=(Get-Content -LiteralPath (Join-Path 'scripts' $file) -Raw).Replace('http://127.0.0.1:5202', "http://127.0.0.1:$port")
    if($file -eq 'Test-Phase07PrivateReviewExports.ps1'){
       $source=$source.Replace('@{role=$role}', '@{role=$role;alias=($(if($role -eq "Owner"){2}else{1}))}').Replace("@{role='Owner';alias=2}", "@{role='Owner';alias=1}")
       $before=@'
function ManagerIds {
  $values=& sqlcmd -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -h -1 -Q "SET NOCOUNT ON;SELECT CONVERT(varchar(36),Id) FROM dbo.AspNetUsers WHERE UserName LIKE 'PREVIEW-MANAGER-%';"
  if($LASTEXITCODE){throw 'Could not identify disposable managers'}
  @($values|Where-Object {$_ -cmatch '^[0-9a-fA-F-]{36}$'})
}
$originalManagerIds=@(ManagerIds)
$s=@{}
'@
       $after=@'
$createdManagerIds=@(ManagerIds|Where-Object {$_ -notin $originalManagerIds})
if($createdManagerIds.Count -ne 1){throw 'Current isolated manager not uniquely identified'}
$managerId=[guid]::Parse($createdManagerIds[0]).ToString('D')
$client=New-Object Microsoft.PowerShell.Commands.WebRequestSession
'@
       $source=$source.Replace('$s=@{}',$before).Replace('$client=New-Object Microsoft.PowerShell.Commands.WebRequestSession',$after)
       $source=$source.Replace("UserName LIKE 'PREVIEW-MANAGER-%');",'Id=''$managerId'');')


    }
    $env:KAFE2_WEB_SANDBOX=$name
    & ([scriptblock]::Create($source)) -Database $name
 } finally {
    $env:KAFE2_WEB_SANDBOX=$prev
    if(!$process.HasExited){$process.Kill();$process.WaitForExit()}
    $process.Dispose()
 }
}
