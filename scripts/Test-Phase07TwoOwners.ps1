[CmdletBinding()]
param([string]$Database)
$ErrorActionPreference='Stop'
if($Database -notmatch '^Kafe2_Demo_[a-f0-9]{12}$' -or $Database -ne $env:KAFE2_WEB_SANDBOX){throw 'Only current isolated preview DB is allowed'}
$base='http://127.0.0.1:5202'
$path=$base+'/api/discovery/ops'
function Need($condition,$text){if(!$condition){throw $text}}
function Api($session,$leaf,$status,$body,$origin=$base){
 $p=@{Uri="$path$leaf";Method='Post';WebSession=$session;Headers=@{Origin=$origin};ContentType='application/json';Body=($body|ConvertTo-Json -Compress -Depth 12);SkipHttpErrorCheck=$true;TimeoutSec=10}
 $r=Invoke-WebRequest @p
 Need ($r.StatusCode -eq $status) "POST $leaf -> $($r.StatusCode), expected $status"
 if($r.Content -and $r.Headers.'Content-Type' -match 'json'){$r.Content|ConvertFrom-Json}
}
function Login($n){
 $session=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
 Api $session '/signin' 200 @{role=$n}|Out-Null
 $session
}
function Sql([string]$q){
 $r=sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -b -W -h -1 -l 8 -Q ("SET NOCOUNT ON; "+$q)
 if($LASTEXITCODE){throw 'Synthetic CMS fixture SQL failed'}
 @($r|Where-Object {$_.Trim()})
}

function Owner([int]$alias){
 $session=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
 Api $session '/signin' 200 @{role='owner';alias=$alias}|Out-Null
 $session
}
function ReadFile($session,[string]$format){
 $r=Invoke-WebRequest -Uri "$path/growth-v2/download/$format" -WebSession $session -SkipHttpErrorCheck -TimeoutSec 35
 Need ($r.StatusCode -eq 200 -and $r.Content -is [byte[]]) "$format file was not returned"
 $r.Content
}
function ExcelText($session){
 $bytes=[byte[]](ReadFile $session 'xlsx')
 $mem=[IO.MemoryStream]::new($bytes);$zip=[IO.Compression.ZipArchive]::new($mem)
 try{$reader=[IO.StreamReader]::new($zip.GetEntry('xl/worksheets/sheet1.xml').Open());try{$reader.ReadToEnd()}finally{$reader.Dispose()}}
 finally{$zip.Dispose();$mem.Dispose()}
}
$a=Owner 1
$b=Owner 2
$x=Invoke-RestMethod "$path/dashboard" -WebSession $a
$y=Invoke-RestMethod "$path/dashboard" -WebSession $b
$id1=$x.branches[0].id;$id2=$y.branches[0].id
$name1=$x.branches[0].name;$name2=$y.branches[0].name
Need ($id1 -and $id2 -and $id1 -ne $id2 -and $id1 -notin @($y.branches.id) -and $id2 -notin @($x.branches.id)) 'V1 dashboards mixed owner branch access'
$ep='/growth-v2/owner'
Api $a $ep 200 @{action='list';branchId=$id1}|Out-Null
Api $b $ep 200 @{action='list';branchId=$id2}|Out-Null
Api $a $ep 404 @{action='list';branchId=$id2}|Out-Null
Api $b $ep 404 @{action='list';branchId=$id1}|Out-Null
$bad=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
Api $bad '/signin' 400 @{role='marketer';alias=2}|Out-Null
Api $bad '/signin' 400 @{role='owner';alias=3}|Out-Null
$xl1=ExcelText $a;$xl2=ExcelText $b
Need ($xl1.Contains($name1) -and !$xl1.Contains($name2) -and $xl2.Contains($name2) -and !$xl2.Contains($name1)) 'Excel reports contain the other owner branch'
foreach($session in @($a,$b)){
 $bytes=[byte[]](ReadFile $session 'pdf')
 Need ($bytes.Length -gt 1000 -and [Text.Encoding]::ASCII.GetString($bytes,0,5) -eq '%PDF-') 'Actual PDF renderer did not return a PDF'
}
'PASS two owners: distinct V1 dashboards, cross-branch requests denied, two isolated Persian spreadsheets and two PDFs returned.'
