using System.Reflection;
using System.Text.Json;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
var name = "Kafe2_Demo_" + Guid.NewGuid().ToString("N")[..12];
var settings = new SqlConnectionStringBuilder {
    DataSource = @"(localdb)\MSSQLLocalDB", InitialCatalog = "master",
    IntegratedSecurity = true, TrustServerCertificate = true, Pooling = false
};
await using var admin = new SqlConnection(settings.ConnectionString);
await admin.OpenAsync();
async Task Admin(string sql) {
    await using var command = new SqlCommand(sql, admin);
    await command.ExecuteNonQueryAsync();
}
await Admin($"CREATE DATABASE [{name}]");
try {
    settings.InitialCatalog = name;
    Environment.SetEnvironmentVariable("KAFE2_WEB_GROWTH_PREVIEW","isolated");
    await using var core = new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>()
        .UseSqlServer(settings.ConnectionString).Options);
    var a = Guid.NewGuid();
    var b = Guid.NewGuid();
    var city = Guid.NewGuid();
    var now = new DateTimeOffset(2026,12,20,12,0,0,TimeSpan.Zero);
    // Projection-only fixture. No business mutations or live services.
    await core.Database.ExecuteSqlRawAsync("CREATE SCHEMA v2");
    await core.Database.ExecuteSqlInterpolatedAsync($"""
        CREATE TABLE Businesses(Id uniqueidentifier,Type int,RecruitedById uniqueidentifier);
        CREATE TABLE Branches(Id uniqueidentifier,BusinessId uniqueidentifier,CityId uniqueidentifier,Name nvarchar(50),OwnerAcceptance int,MapReview int,BusinessReview int);
        CREATE TABLE ScopedRoleAssignments(UserId uniqueidentifier,BranchId uniqueidentifier,RoleId uniqueidentifier);
        CREATE TABLE RolePermissions(RoleId uniqueidentifier,PermissionKey nvarchar(64));
        CREATE TABLE Purchases(Id uniqueidentifier,BranchId uniqueidentifier);
        CREATE TABLE v2.FeatureActivations(Feature int,Enabled bit);
        INSERT v2.FeatureActivations VALUES(5,1);
        CREATE TABLE v2.MarketerRewardPeriods(Id uniqueidentifier,ProgramId uniqueidentifier,MarketerId uniqueidentifier,BranchId uniqueidentifier);
        CREATE TABLE v2.MarketerRewardEvents(Id uniqueidentifier,PeriodId uniqueidentifier,ProgramId uniqueidentifier,BeneficiaryId uniqueidentifier,PurchaseId uniqueidentifier,GrantedRial bigint,RecordedUtc datetimeoffset);
        CREATE TABLE v2.MarketerPayoutPreviewEvents(AwardId uniqueidentifier,State int,RecordedUtc datetimeoffset,Revision int);
        DECLARE @role uniqueidentifier=NEWID(), @program uniqueidentifier=NEWID(), @now datetimeoffset={now};
        DECLARE @shops TABLE(id uniqueidentifier DEFAULT NEWID(),label nvarchar(50),actor uniqueidentifier,kind int,area uniqueidentifier,approved int);
        INSERT @shops(label,actor,kind,area,approved) VALUES
          ('intro1',{a},1,{city},1),('intro2',{a},1,{city},0),('assigned',NULL,1,{city},1),
          ('other',{b},1,{city},1),('restaurant',{a},2,{city},1),('away',{a},1,NEWID(),1);
        INSERT Businesses SELECT id,kind,actor FROM @shops;
        INSERT Branches SELECT id,id,area,label,1,1,approved FROM @shops;
        INSERT ScopedRoleAssignments SELECT {a},id,@role FROM @shops WHERE label='assigned';
        INSERT RolePermissions VALUES(@role,'Offers.Draft');
        DECLARE @events TABLE(id uniqueidentifier DEFAULT NEWID(),shop uniqueidentifier,actor uniqueidentifier,amount bigint,age int);
        INSERT @events(shop,actor,amount,age)
        SELECT s.id,COALESCE(s.actor,{a}),v.amount,v.age FROM @shops s JOIN
        (VALUES ('intro1',10000,2),('assigned',20000,10),('intro2',30000,40),
          ('other',90000,1),('away',70000,1),('restaurant',80000,1),
          ('intro1',40000,0),('intro2',50000,91)) v(label,amount,age) ON s.label=v.label;
        INSERT Purchases SELECT id,shop FROM @events;
        INSERT v2.MarketerRewardPeriods SELECT id,@program,actor,shop FROM @events;
        INSERT v2.MarketerRewardEvents SELECT id,id,@program,actor,id,amount,DATEADD(day,-age,@now) FROM @events;
        INSERT v2.MarketerPayoutPreviewEvents SELECT id,1,DATEADD(day,-8,@now),1 FROM @events WHERE amount=20000;
        INSERT v2.MarketerPayoutPreviewEvents SELECT id,2,DATEADD(day,-1,@now),2 FROM @events WHERE amount=20000;
        """);
    var reader = typeof(Kafe2.Web.MarketerInsightsRange).Assembly.GetType("GrowthSandboxUi",true)!
        .GetMethod("MarketerInsights", BindingFlags.Static|BindingFlags.NonPublic)!;
    async Task<JsonElement> Read(Guid actor,int days) {
        var result = await (Task<IResult>)reader.Invoke(null,[core,actor,city,days,now,CancellationToken.None])!;
        return JsonSerializer.SerializeToElement(((IValueHttpResult)result).Value,JsonSerializerOptions.Web);
    }
    var reports = new List<JsonElement>();
    foreach(var days in new[]{7,30,90}) reports.Add(await Read(a,days));
    var other = await Read(b,90);
    var failed = 0;
    void Check(bool ok,string label) {
        Console.WriteLine($"{(ok?"PASS":"FAIL")} {label}");
        if(!ok) failed++;
    }
    static decimal Money(JsonElement r,string field) => r.GetProperty("financial").GetProperty(field).GetDecimal();
    var cafes = reports[0].GetProperty("cafes").EnumerateArray().ToArray();
    Check(reports.All(r=>r.GetProperty("introducedCount").GetInt32()==2 && r.GetProperty("approvedIntroducedCount").GetInt32()==1)
        && cafes.Length==3 && cafes.Single(c=>!c.GetProperty("introduced").GetBoolean()).GetProperty("name").GetString()=="assigned","01 introduced / approved / delegated");
    Check(other.GetProperty("cafes").GetArrayLength()==1 && Money(other,"earnedRial")==90000 &&
        reports.All(r=>r.GetProperty("settlements").EnumerateArray().All(x=>x.GetProperty("branchName").GetString() is not ("other" or "away"))),"02 marketer and city isolation");
    var earned = reports.Select(r=>Money(r,"earnedRial")).ToArray();
    Check(earned.SequenceEqual(new decimal[]{10000,30000,60000}),"03 earned 7/30/90 = "+string.Join(",",earned));
    Check(reports.Select(r=>Money(r,"pendingRial")).SequenceEqual(new decimal[]{10000,10000,40000}) &&
        reports.All(r=>Money(r,"simulatedPaidRial")==20000 && !r.GetProperty("bankConnected").GetBoolean()
        && r.GetProperty("financial").GetProperty("bankPaidRial").ValueKind==JsonValueKind.Null
        && r.GetProperty("settlements").EnumerateArray().Single(x=>x.GetProperty("status").GetString()=="simulated_paid").GetProperty("amountRial").GetInt64()==20000),"04 pending vs simulated payout by status date");
    Check(reports.All(r=>{
        var from=r.GetProperty("fromUtc").GetDateTimeOffset();
        var rows=r.GetProperty("settlements").EnumerateArray().ToArray();
        return rows.Where(x=>x.GetProperty("earnedAtUtc").GetDateTimeOffset()>=from).Sum(x=>x.GetProperty("amountRial").GetDecimal())==Money(r,"earnedRial")
          && r.GetProperty("series").EnumerateArray().Sum(x=>x.GetProperty("earnedRial").GetDecimal())==Money(r,"earnedRial")
          && new[]{"earnedRial","pendingRial","simulatedPaidRial"}.All(k=>r.GetProperty("branchMetrics").EnumerateArray().Sum(x=>x.GetProperty(k).GetDecimal())==Money(r,k))
          && rows.All(x=>cafes.Any(c=>c.GetProperty("id").GetGuid()==x.GetProperty("branchId").GetGuid()));
    }),"05 cafe rows / series / branch metrics reconcile");
    Environment.ExitCode=failed==0?0:1;
} finally {
    await Admin($"DROP DATABASE [{name}]");
    Console.WriteLine("Temporary LocalDB dropped");
}

