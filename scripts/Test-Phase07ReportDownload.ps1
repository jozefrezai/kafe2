$ErrorActionPreference='Stop'
$base='http://127.0.0.1:5202'
$path='/api/discovery/ops'
$download=$base+$path+'/growth-v2/download'
function Need($condition,$text){if(!$condition){throw $text}}
function Request($url,$session){
    Invoke-WebRequest -Uri $url -WebSession $session -SkipHttpErrorCheck -TimeoutSec 35
}
function SignIn($role){
    $session=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
    $res=Invoke-WebRequest -Uri ($base+$path+'/signin') -Method Post -WebSession $session -Headers @{Origin=$base} -ContentType 'application/json' -Body (@{role=$role}|ConvertTo-Json -Compress) -SkipHttpErrorCheck -TimeoutSec 9
    Need ($res.StatusCode -eq 200) "Cannot sign in as $role in isolated preview"
    $session
}
$anon=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
Need ((Request "$download/xlsx" $anon).StatusCode -eq 401) 'Anonymous download was not denied'
$marketer=SignIn 'marketer'
Need ((Request "$download/pdf" $marketer).StatusCode -eq 403) 'Marketer got a branch financial export'
$manager=SignIn 'manager'
Need ((Request "$download/xlsx" $manager).StatusCode -eq 404) 'Manager without explicit growth reporting scope obtained a financial export'
$owner=SignIn 'owner'
$test=Get-Date -Format 'yyyy-MM-dd'
Need ((Request "$download/pdf?from=$test&until=$test" $owner).StatusCode -eq 400) 'Invalid dates were accepted'
$book=Request "$download/xlsx" $owner
Need ($book.StatusCode -eq 200 -and $book.Headers.'Content-Type' -match 'spreadsheetml') 'Owner spreadsheet failed'
$print=Request "$download/pdf" $owner
Need ($print.StatusCode -eq 200 -and $print.Headers.'Content-Type' -match 'application/pdf') 'Owner PDF failed'
Need ($book.Content -is [byte[]] -and $book.Content.Length -gt 1000 -and $book.Content[0] -eq 80 -and $book.Content[1] -eq 75) 'Invalid XLSX package'
Need ($print.Content -is [byte[]] -and [Text.Encoding]::ASCII.GetString($print.Content,0,5) -eq '%PDF-') 'Invalid PDF'
$mem=[IO.MemoryStream]::new($book.Content)
$zip=[IO.Compression.ZipArchive]::new($mem)
try{
 $sheet=[IO.StreamReader]::new($zip.GetEntry('xl/worksheets/sheet1.xml').Open())
 try{$xml=$sheet.ReadToEnd()}finally{$sheet.Dispose()}
 Need ($xml -match 'rightToLeft="1"' -and $xml -match '[\u0600-\u06FF]') 'Persian RTL content missing'
 Need ($xml -notmatch 'private|@|<f>') 'Unexpected private/formula data in export'
 $r=Invoke-RestMethod -Uri ($base+$path+'/growth-v2') -WebSession $owner
 foreach($b in $r.report){Need ($xml.Contains([string]$b.name)) 'Authorized branch missing in export'}
 Need (([regex]::Matches($xml,'<row ')).Count -eq (1+@($r.report).Count)) 'Report contains rows beyond owner scope'
}finally{$zip.Dispose();$mem.Dispose()}
'PASS owner downloaded XLSX and actual PDF; Persian RTL sheet; row scope verified; ungranted manager, marketer, anonymous denied; malformed date rejected.'

