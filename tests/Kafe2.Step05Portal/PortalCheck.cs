using System.Diagnostics;
using System.Security.Cryptography;
using Kafe2.Application.Finance;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
var bin=Path.GetFullPath(args[0]);
var port=Enumerable.Range(5189,14).Except(System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties()
    .GetActiveTcpListeners().Select(x=>x.Port)).First();
var name="Kafe2_Demo_"+Guid.NewGuid().ToString("N")[..12];
var cs=new SqlConnectionStringBuilder {DataSource=@"(localdb)\MSSQLLocalDB", InitialCatalog="master",
    IntegratedSecurity=true,TrustServerCertificate=true,Pooling=false};
await using var admin=new SqlConnection(cs.ConnectionString);
await admin.OpenAsync();
async Task<bool> Exists() => await new SqlCommand($"SELECT CONVERT(int,DB_ID('{name}'))",admin).ExecuteScalarAsync() is int;
if(await Exists()) throw new Exception("Fixture name collision");
var env=new Dictionary<string,string>{
    ["KAFE2_WEB_SANDBOX"]=name,["KAFE2_DEMO_DATABASE"]=name,["KAFE2_WEB_PREVIEW_PORT"]=port.ToString(),
    ["KAFE2_UI13_SHARED_JOURNEY"]="1",["KAFE2_WEB_GROWTH_PREVIEW"]="isolated",
    ["KAFE2_UI13_DEMO_MARKETER_PASSWORD"]=Convert.ToHexString(RandomNumberGenerator.GetBytes(18)),
    ["KAFE2_UI13_DEMO_MANAGER_PASSWORD"]=Convert.ToHexString(RandomNumberGenerator.GetBytes(18)),
    ["KAFE2_PLAYWRIGHT_CORE"]=Path.GetFullPath("artifacts/ui13-gate01/playwright/node_modules/playwright-core"),
    ["Logging__LogLevel__Default"]="None",["DOTNET_GENERATE_ASPNET_CERTIFICATE"]="false"
};
Process Start(string exe,params string[] arguments){
    var info=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
        RedirectStandardOutput=true,RedirectStandardError=true};
    foreach(var key in info.Environment.Keys.Where(k=>k.StartsWith("KAFE2_")||k.StartsWith("ASPNETCORE_")).ToArray())
        info.Environment.Remove(key);
    foreach(var pair in env) info.Environment[pair.Key]=pair.Value;
    foreach(var arg in arguments) info.ArgumentList.Add(arg);
    var p=Process.Start(info)!;
    p.BeginErrorReadLine();
    return p;
}
void Stop(Process? p){
    if(p is null)return;
    if(!p.HasExited){p.Kill(true);p.WaitForExit();}
    p.Dispose();
}
Process? web=null, browser=null,seed=null;
using var timer=new CancellationTokenSource(TimeSpan.FromMinutes(3));
try{
    Console.WriteLine("Temporary fixture "+name);
    seed=Start("dotnet",Path.Combine(bin,"Kafe2.Demo/release/Kafe2.Demo.dll"),"--seed-only");
    await seed.WaitForExitAsync(timer.Token);
    if(seed.ExitCode!=0) throw new Exception("Synthetic seed failed");
    cs.InitialCatalog=name;
    await using var core=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(cs.ConnectionString).Options);

    foreach(var offer in await core.Set<BranchOffer>().AsNoTracking().ToListAsync()){
        var customer=Guid.NewGuid();
        core.Users.Add(new KafeUser {Id=customer,UserName="step05-"+customer.ToString("N")});
        await core.SaveChangesAsync();
        core.ChangeTracker.Clear();
        var order=await new CheckoutStarter(core,new Clock()).StartAsync(customer,
            new(Guid.NewGuid(),offer.BranchId,offer.Id,null,new DateTimeOffset(2026,12,14,13,30,0,TimeSpan.Zero),
                2,PurchaseKind.PrepaidCredit,3000000,null,0),timer.Token);
        if(order.PaymentId is null) throw new Exception("Synthetic purchase "+order.Outcome);
        core.ChangeTracker.Clear();
    }
    await core.Database.ExecuteSqlRawAsync("CREATE SCHEMA v2");
    await core.Database.ExecuteSqlRawAsync("""
        CREATE TABLE v2.FeatureActivations(Feature int,Enabled bit);
        INSERT v2.FeatureActivations VALUES(5,1);
        CREATE TABLE v2.MarketerRewardPeriods(Id uniqueidentifier,ProgramId uniqueidentifier,MarketerId uniqueidentifier,BranchId uniqueidentifier);
        CREATE TABLE v2.MarketerRewardEvents(Id uniqueidentifier,PeriodId uniqueidentifier,ProgramId uniqueidentifier,BeneficiaryId uniqueidentifier,PurchaseId uniqueidentifier,GrantedRial bigint,RecordedUtc datetimeoffset);
        CREATE TABLE v2.MarketerPayoutPreviewEvents(AwardId uniqueidentifier,State int,RecordedUtc datetimeoffset,Revision int);
        """);
    web=Start("dotnet",Path.Combine(bin,"Kafe2.Web/release/Kafe2.Web.dll"),"--contentRoot",Path.GetFullPath("src/Kafe2.Web"));
    web.BeginOutputReadLine();
    Console.WriteLine($"Loopback port {port}");
    browser=Start("node","tests/Kafe2.Step05Portal/portal.cjs");
    while(await browser.StandardOutput.ReadLineAsync(timer.Token) is string line){
        Console.WriteLine(line);
        if(line!="READY")continue;
        // Seed both a delegated branch and an inaccessible branch after ordinary sign-in.
        await core.Database.ExecuteSqlRawAsync("""
            DECLARE @actor uniqueidentifier=(SELECT Id FROM AspNetUsers WHERE UserName LIKE 'PREVIEW-MARKETER-%');
            DECLARE @program uniqueidentifier=NEWID();
            INSERT v2.MarketerRewardPeriods SELECT NEWID(),@program,@actor,Id FROM Branches;
            INSERT v2.MarketerRewardEvents
            SELECT NEWID(),p.Id,@program,@actor,o.Id,v.amount,DATEADD(day,-v.age,SYSUTCDATETIME())
            FROM v2.MarketerRewardPeriods p JOIN Purchases o ON o.BranchId=p.BranchId
            JOIN Branches b ON b.Id=p.BranchId
            CROSS JOIN (VALUES(2,10000),(10,20000),(40,30000),(95,50000)) v(age,amount);
            IF @@ROWCOUNT<>8 THROW 50000,'Unexpected fixture size',1;
            """);
        await browser.StandardInput.WriteLineAsync("seeded");
    }
    await browser.WaitForExitAsync(timer.Token);
    if(browser.ExitCode!=0)throw new Exception("Browser check failed");
}catch(Exception e){Console.WriteLine("ERROR "+e.GetType().Name+" "+(e is SqlException se?se.Number.ToString():e.Message)); Environment.ExitCode=1;}finally{
    Stop(browser);Stop(web);Stop(seed);
    if(await Exists()){
        await new SqlCommand($"DROP DATABASE [{name}]",admin).ExecuteNonQueryAsync();
        if(await Exists())throw new Exception("Cleanup failed");
        Console.WriteLine("Disposable LocalDB removed and absence verified");
    }
}
sealed class Clock:TimeProvider{
    public override DateTimeOffset GetUtcNow()=>new(2026,12,14,10,30,0,TimeSpan.Zero);
}
