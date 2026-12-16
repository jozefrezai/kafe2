param([string]$Database,[guid]$Branch,[guid]$Offer,$Customer,$ReportOwner)
$ErrorActionPreference='Stop'
if($Database -notmatch '^Kafe2_Demo_[a-f0-9]{12}$' -or $Database -ne $env:KAFE2_WEB_SANDBOX){throw 'Exact isolated database required'}
$base='http://127.0.0.1:5202'
$stage='/api/discovery/ops'
$progressPreference='SilentlyContinue'
function Need($ok,$msg){if(!$ok){throw $msg}}
function Post($leaf,$session,$data){
 $r=Invoke-WebRequest -Method Post -Uri ($base+$leaf) -Headers @{Origin=$base} -WebSession $session -ContentType 'application/json' -Body ($data|ConvertTo-Json -Compress) -SkipHttpErrorCheck -TimeoutSec 15
 Need ($r.StatusCode -eq 200) "Unexpected $($r.StatusCode) for $leaf"
 if($r.Content -and $r.Headers.'Content-Type' -match 'json'){$r.Content|ConvertFrom-Json}
}
# Verify opt-out, provider failure, and replay using the existing controlled test on the current package.
& scripts/Test-Phase08NotifyExistingSession.ps1 -Database $Database -ExistingCustomer $Customer
$manager=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
Post "$stage/signin" $manager @{role='Manager'}|Out-Null
$anon=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
function Report($query,$session,$status=200){
 $r=Invoke-WebRequest -Uri "$base$stage/growth-v2/reports$query" -WebSession $session -SkipHttpErrorCheck -TimeoutSec 10
 Need ($r.StatusCode -eq $status) "Report status expected $status received $($r.StatusCode)"
 if($status -eq 200){$r.Content|ConvertFrom-Json}
}
if($null -eq $ReportOwner){throw 'Authorized report owner is required'}
$dash=Invoke-RestMethod "$base$stage/dashboard" -WebSession $ReportOwner
$reportBranch=[guid]$dash.branches[0].id
$detail=Invoke-RestMethod "$base/api/v1/branches/$reportBranch"
$reportCity=[guid]$detail.cityId
$persian=[Globalization.PersianCalendar]::new()
$zone=[TimeZoneInfo]::FindSystemTimeZoneById('Asia/Tehran')
function Boundary([int]$month){
 $local=$persian.ToDateTime(1405,$month,1,0,0,0,0)
 [datetimeoffset]::new([TimeZoneInfo]::ConvertTimeToUtc($local,$zone),[timespan]::Zero)
}
$from=Boundary 9;$until=Boundary 10;$later=Boundary 11
function Query($a,$b){'?city={0}&from={1}&until={2}' -f $reportCity,[uri]::EscapeDataString($a.ToString('o')),[uri]::EscapeDataString($b.ToString('o'))}
function BookingCount($q){
 $row=@((Report $q $ReportOwner).rows|Where-Object branchId -eq $reportBranch)
 Need ($row.Count -eq 1) 'Scoped report fixture should return its real branch row'
 [long]$row[0].bookings
}
$current=Query $from $until;$nextMonth=Query $until $later
$before=BookingCount $current;$after0=BookingCount $nextMonth
$foreign=(Invoke-RestMethod "$base/api/v1/cities").items | Where-Object id -ne $reportCity | Select-Object -First 1
Report ('?city='+$foreign.id) $ReportOwner 404|Out-Null
$values=@($from.AddSeconds(-1),$from,$until.AddSeconds(-1),$until)
$sql="SET NOCOUNT ON; SET XACT_ABORT ON; BEGIN TRAN; DECLARE @Seat uniqueidentifier=(SELECT TOP(1) Id FROM dbo.SeatResources WHERE BranchId='$reportBranch'); DECLARE @Customer uniqueidentifier=(SELECT TOP(1) CustomerId FROM dbo.Bookings WHERE BranchId='$reportBranch'); IF @Seat IS NULL OR @Customer IS NULL THROW 51000,'Report fixture not ready',1;"
foreach($value in $values){
 $stamp=$value.ToString('o')
 $sql+=" INSERT dbo.Bookings(Id,BranchId,SeatResourceId,CustomerId,PartySize,StartsUtc,VisitEndsUtc,BlocksUntilUtc,State) VALUES(NEWID(),'$reportBranch',@Seat,@Customer,2,'$stamp',DATEADD(minute,30,CONVERT(datetimeoffset(7),'$stamp',127)),DATEADD(minute,35,CONVERT(datetimeoffset(7),'$stamp',127)),2);"
}
$insertLog=sqlcmd -I -S '(localdb)\MSSQLLocalDB' -E -d $Database -W -h-1 -b -Q ($sql+' COMMIT;')
Need ($LASTEXITCODE -eq 0) ('Synthetic calendar fixture failed: '+($insertLog -join ' '))
Need ((BookingCount $current) -eq ($before+2) -and (BookingCount $nextMonth) -eq ($after0+1)) 'Persian month boundary count mismatch'
'PASS: Persian month includes the start, excludes the exact next-month boundary; authorized owner gets only their city.'
function Sequential([string]$label,[string]$path){
 $m=[Collections.Generic.List[double]]::new()
 $warm=Invoke-WebRequest -Uri ($base+$path) -WebSession $anon -TimeoutSec 8
 Need ($warm.StatusCode -eq 200) "Unable to warm $label"
 foreach($i in 1..15){
  $st=[Diagnostics.Stopwatch]::StartNew()
  $r=Invoke-WebRequest -Uri ($base+$path) -WebSession $anon -TimeoutSec 8
  $st.Stop()
  Need ($r.StatusCode -eq 200) "Sequential workload failed: $label"
  $m.Add($st.Elapsed.TotalMilliseconds)
 }
 $m.Sort()
 '{0}: n=15 errors=0 p50={1:F2}ms p95={2:F2}ms' -f $label,$m[7],$m[14]
}
Sequential 'V2 home' '/'
Sequential 'V2 discovery' '/api/discovery'
Sequential 'V2 branch capacity' ('/api/discovery/branch/{0}?offerId={1}&party=2' -f $Branch,$Offer)
if(-not ('Kafe2Phase08Perf' -as [type])){
 Add-Type -TypeDefinition @"
using System;
using System.Net;
using System.Net.Http;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Linq;
using System.Text;
public static class Kafe2Phase08Perf
{
  public static async Task<double[]> Burst(HttpClient client,string url,string body,int size)
  {
    return await Task.WhenAll(Enumerable.Range(0,size).Select(async i=>{
      var w=Stopwatch.StartNew();
      using(var request=new HttpRequestMessage(String.IsNullOrEmpty(body)?HttpMethod.Get:HttpMethod.Post,url))
      {
        if(!String.IsNullOrEmpty(body))request.Content=new StringContent(body,Encoding.UTF8,"application/json");
        using(var response=await client.SendAsync(request))
        {
          if(response.StatusCode!=HttpStatusCode.OK)throw new InvalidOperationException(((int)response.StatusCode).ToString());
          await response.Content.ReadAsByteArrayAsync();
        }
      }
      return w.Elapsed.TotalMilliseconds;
    }));
  }
}
"@
}
function Burst($label,$session,$path,$body=$null){
 $handler=[Net.Http.HttpClientHandler]::new();$handler.CookieContainer=$session.Cookies
 $http=[Net.Http.HttpClient]::new($handler);$http.Timeout=[timespan]::FromSeconds(10)
 $http.DefaultRequestHeaders.Add('Origin',$base)
 try{
  $null=[Kafe2Phase08Perf]::Burst($http,($base+$path),$body,1).GetAwaiter().GetResult()
  $all=[Collections.Generic.List[double]]::new()
  foreach($window in 1..8){
   $results=[Kafe2Phase08Perf]::Burst($http,($base+$path),$body,6).GetAwaiter().GetResult()
   foreach($v in $results){$all.Add($v)}
  }
  Need ($all.Count -eq 48) "Burst sample count for $label"
  $all.Sort()
  '{0}: n=48 concurrency=6 errors=0 p50={1:F2}ms p95={2:F2}ms' -f $label,$all[23],$all[45]
 }finally{$http.Dispose()}
}
Burst 'Search reads' $anon '/api/discovery'
Burst 'Authorized populated report reads' $ReportOwner ("$stage/growth-v2/reports"+$current)
Burst 'Notification queue reads' $manager "$stage/growth-v2/notify-test" '{"action":"list"}'
'Local HTTP on two-city fixture only. Timings are not production capacity; there was no external enqueue or live send.'
