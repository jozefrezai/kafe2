[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
$prior=@{
 TEST=$env:KAFE2_TEST_DATABASE;V2=$env:KAFE2_V2_LOCALDB;SPONSOR=$env:KAFE2_TEST_SPONSORED;DESIGN=$env:KAFE2_DESIGN_SQL
}
$name='Kafe2_Test_Phase01_'+[Guid]::NewGuid().ToString('N').Substring(0,12)
if($name -notmatch '^Kafe2_Test_Phase01_[a-f0-9]{12}$'){throw 'Disposable database name was invalid'}
try {
 $env:KAFE2_TEST_DATABASE=$name;$env:KAFE2_V2_LOCALDB=$name;$env:KAFE2_TEST_SPONSORED='isolated'
 $env:KAFE2_DESIGN_SQL="Server=(localdb)\MSSQLLocalDB;Database=$name;Integrated Security=true;TrustServerCertificate=true;Connect Timeout=10"
 dotnet build src/Kafe2.Infrastructure --no-restore
 if($LASTEXITCODE){throw 'Migration build failed'}
 foreach($context in @('KafeDbContext','KafeGrowthDbContext')){
  dotnet tool run dotnet-ef database update --no-build --project src/Kafe2.Infrastructure --startup-project src/Kafe2.Infrastructure --context $context
  if($LASTEXITCODE){throw "Only isolated migration for $context failed"}
 }
 dotnet build Kafe2.sln -c Release --no-restore
 if($LASTEXITCODE){throw 'Release build failed'}
 dotnet test Kafe2.sln -c Release --no-build --no-restore
 if($LASTEXITCODE){throw 'SQL and other regression tests failed'}
}finally{
  $env:KAFE2_TEST_DATABASE=$prior.TEST;$env:KAFE2_V2_LOCALDB=$prior.V2
  $env:KAFE2_TEST_SPONSORED=$prior.SPONSOR;$env:KAFE2_DESIGN_SQL=$prior.DESIGN
}

