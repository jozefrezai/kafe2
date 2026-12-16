using System.Globalization;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

internal static class BirthdayProbe
{
    internal static async Task Run()
    {
        var f=new KafeGrowthDesignFactory();
        KafeGrowthDbContext Open()=>f.CreateDbContext([]);
        await using var target=Open();
        await using var v1=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(target.Database.GetConnectionString()).Options);
        var city=await v1.Cities.OrderBy(c=>c.Id).Select(x=>x.Id).FirstAsync();
        var global=new KafeUser {Id=Guid.NewGuid()};var cityManager=new KafeUser {Id=Guid.NewGuid()};var customer=new KafeUser {Id=Guid.NewGuid()};
        var role=new IdentityRole<Guid> {Id=Guid.NewGuid()};
        if(!await v1.Set<Permission>().AnyAsync(x=>x.Key=="Growth.Flags"))v1.Add(new Permission {Key="Growth.Flags"});
        v1.AddRange(global,cityManager,customer,role,new RolePermission {RoleId=role.Id,PermissionKey="Growth.Flags"},
            new ScopedRoleAssignment {Id=Guid.NewGuid(),RoleId=role.Id,UserId=global.Id},
            new ScopedRoleAssignment {Id=Guid.NewGuid(),RoleId=role.Id,UserId=cityManager.Id,CityId=city});
        await v1.SaveChangesAsync();

        var persian=new PersianCalendar();
        var raw=persian.ToDateTime(1405,7,1,6,0,0,0);
        var tick=new DateTimeOffset(raw,TimeSpan.Zero);
        var clock=new Clock(tick);
        var zone=TimeZoneInfo.FindSystemTimeZoneById("Asia/Tehran");
        var profile=new SyntheticBirthdayProfile(customer.Id,DateOnly.FromDateTime(persian.ToDateTime(1370,7,1,0,0,0,0)),true);
        var program=new RewardProgram {Id=Guid.NewGuid(),Code="qa-"+Guid.NewGuid().ToString("N"),Kind=RewardProgramKind.Birthday,Enabled=true};
        target.AddRange(program,new RewardPolicyVersion {Id=Guid.NewGuid(),ProgramId=program.Id,Revision=1,FundingSource=RewardFundingSource.Platform,
            FixedAwardRial=25000,GiftLifetimeDays=10,EffectiveFromUtc=tick.AddDays(-1)});
        await target.SaveChangesAsync();
        var revision=(await target.FeatureActivations.AsNoTracking().SingleAsync(x=>x.Feature==GrowthFeature.BirthdayGift)).Revision;

        await using(var b=Open())
            Equal(SyntheticBirthdayOutcome.Disabled,(await new SyntheticBirthdayGrantWriter(b,clock).ApplyAsync(program.Id,profile,zone,25000)).Outcome);
        await using(var limited=Open())
            Equal(SyntheticGrowthActivationOutcome.Forbidden,(await new SyntheticGrowthActivationWriter(limited,clock)
                .SetAsync(cityManager.Id,GrowthFeature.BirthdayGift,true,revision)).Outcome);
        await using(var trusted=Open())
            Equal(SyntheticGrowthActivationOutcome.Changed,(await new SyntheticGrowthActivationWriter(trusted,clock)
                .SetAsync(global.Id,GrowthFeature.BirthdayGift,true,revision)).Outcome);
        await using(var stale=Open())
            Equal(SyntheticGrowthActivationOutcome.Stale,(await new SyntheticGrowthActivationWriter(stale,clock)
                .SetAsync(global.Id,GrowthFeature.BirthdayGift,false,revision)).Outcome);
        await using(var noConsent=Open())
            Equal(SyntheticBirthdayOutcome.Ineligible,(await new SyntheticBirthdayGrantWriter(noConsent,clock)
                .ApplyAsync(program.Id,profile with {ExplicitConsent=false},zone,25000)).Outcome);
        await using var a=Open();await using var b2=Open();
        var results=await Task.WhenAll(new SyntheticBirthdayGrantWriter(a,clock).ApplyAsync(program.Id,profile,zone,25000),
            new SyntheticBirthdayGrantWriter(b2,clock).ApplyAsync(program.Id,profile,zone,25000));
        Equal(1,results.Count(r=>r.Outcome==SyntheticBirthdayOutcome.Granted));
        Equal(1,results.Count(r=>r.Outcome==SyntheticBirthdayOutcome.Replayed));
        var gift=await target.Set<GiftCredit>().AsNoTracking().SingleAsync(x=>x.ProgramId==program.Id&&x.BeneficiaryId==customer.Id);
        Equal("growth:v1:birthday:1405",gift.EventKey);
        Equal(25000L,gift.IssuedRial);
        await using(var finish=Open())
            Equal(SyntheticGrowthActivationOutcome.Changed,(await new SyntheticGrowthActivationWriter(finish,new Clock(tick.AddMinutes(1)))
                .SetAsync(global.Id,GrowthFeature.BirthdayGift,false,revision+1)).Outcome);
        Console.WriteLine("PASS: birthday defaults off, scoped manager and stale changes denied, consent required, one grant in the Persian calendar year under concurrency.");
    }
    private sealed class Clock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow()=>now; }
    private static void Equal<T>(T expected,T actual)
    {
        if(!EqualityComparer<T>.Default.Equals(expected,actual))throw new InvalidOperationException($"Expected {expected}, got {actual}");
    }
}

