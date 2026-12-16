$ErrorActionPreference='Stop'
$here=Split-Path -Parent $MyInvocation.MyCommand.Path
if(-not (Get-Command node -ErrorAction SilentlyContinue)){throw 'Install Node.js, then try again: https://nodejs.org/'}
Write-Host 'Official demo key only. No billing and no production use.'
Write-Host 'Continue only if you are testing from a permitted region and Google has confirmed your personal account is eligible.'
$yes=Read-Host 'Type YES if eligible; or press Enter to preview the local map only'
$prev=$env:KAFE2_GOOGLE_DEMO_KEY
$eligible=$env:KAFE2_GOOGLE_DEMO_ELIGIBLE
try {
 $env:KAFE2_GOOGLE_DEMO_KEY=''
 $env:KAFE2_GOOGLE_DEMO_ELIGIBLE=''
 if($yes -ceq 'YES'){
  $s=Read-Host 'Enter your Google Maps Demo Key here, never in chat' -AsSecureString
  $env:KAFE2_GOOGLE_DEMO_KEY=[Net.NetworkCredential]::new('',$s).Password
  $env:KAFE2_GOOGLE_DEMO_ELIGIBLE='yes'
 }
 & node (Join-Path $here 'server.cjs')
}finally{
 $env:KAFE2_GOOGLE_DEMO_KEY=$prev
 $env:KAFE2_GOOGLE_DEMO_ELIGIBLE=$eligible
}