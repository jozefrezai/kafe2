using System.Globalization;
using Kafe2.Infrastructure.Growth;
using Microsoft.EntityFrameworkCore;

internal static class Phase08BirthdayBoundaryProbe
{
    internal static async Task Run()
    {
        var f=new KafeGrowthDesignFactory();
        KafeGrowthDbContext Open()=>f.CreateDbContext([]);
        await using var db=Open();
        var buyer=(await db.Database.SqlQueryRaw<Guid>(
            "SELECT TOP(1) PayerId AS [Value] FROM dbo.Purchases ORDER BY Id").ToListAsync()).Single();
        var pc=new PersianCalendar();
        var zone=TimeZoneInfo.FindSystemTimeZoneById("Asia/Tehran");
        DateTimeOffset Boundary(int year)=>new(TimeZoneInfo.ConvertTimeToUtc(pc.ToDateTime(year,1,1,0,0,0,0),zone),TimeSpan.Zero);
        var first=Boundary(1405);var next=Boundary(1406);
        var profile=new SyntheticBirthdayProfile(buyer,DateOnly.FromDateTime(pc.ToDateTime(1370,1,1,0,0,0,0)),true);
        var program=new RewardProgram{Id=Guid.NewGuid(),Code=$"p08-bd-{Guid.NewGuid():N}",Kind=RewardProgramKind.Birthday,Enabled=true};
        db.AddRange(program,new RewardPolicyVersion{Id=Guid.NewGuid(),ProgramId=program.Id,Revision=1,FundingSource=RewardFundingSource.Platform,
            FixedAwardRial=25_000,GiftLifetimeDays=10,EffectiveFromUtc=first.AddDays(-1)});
        await db.SaveChangesAsync();
        Equal(SyntheticBirthdayOutcome.Disabled,(await Grant(first)).Outcome);
        var flag=await db.FeatureActivations.SingleAsync(x=>x.Feature==GrowthFeature.BirthdayGift);
        flag.Enabled=true;flag.ChangedUtc=first.AddDays(-1);flag.ChangedByUserId=buyer;flag.Revision++;
        await db.SaveChangesAsync();
        Equal(SyntheticBirthdayOutcome.Granted,(await Grant(first)).Outcome);
        Equal(SyntheticBirthdayOutcome.Replayed,(await Grant(next.AddTicks(-1))).Outcome);
        var simultaneous=await Task.WhenAll(Grant(next),Grant(next));
        Equal(1,simultaneous.Count(x=>x.Outcome==SyntheticBirthdayOutcome.Granted&&x.Rial==25_000));
        Equal(1,simultaneous.Count(x=>x.Outcome==SyntheticBirthdayOutcome.Replayed));
        var keys=await db.Set<GiftCredit>().AsNoTracking().Where(x=>x.ProgramId==program.Id&&x.BeneficiaryId==buyer)
           .OrderBy(x=>x.EventKey).Select(x=>x.EventKey).ToListAsync();
        Equal("growth:v1:birthday:1405|growth:v1:birthday:1406",string.Join("|",keys));
        flag.Enabled=false;flag.ChangedUtc=next.AddTicks(1);flag.Revision++;await db.SaveChangesAsync();
        Console.WriteLine("PASS: birthday defaults off; local midnight of the Persian new year permits exactly one new annual grant, and concurrent replay does not add another.");
        async Task<SyntheticBirthdayResult> Grant(DateTimeOffset t)
        {await using var w=Open();return await new SyntheticBirthdayGrantWriter(w,new Clock(t)).ApplyAsync(program.Id,profile,zone,25_000);}
    }
    private sealed class Clock(DateTimeOffset t):TimeProvider {public override DateTimeOffset GetUtcNow()=>t;}
    private static void Equal<T>(T was,T actual){if(!EqualityComparer<T>.Default.Equals(was,actual))throw new InvalidOperationException($"Expected {was}; got {actual}");}
}
