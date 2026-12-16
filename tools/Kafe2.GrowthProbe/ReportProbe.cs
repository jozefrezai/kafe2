using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static class ReportProbe
{
    internal static async Task Run()
    {
        var factory=new KafeGrowthDesignFactory();
        await using var growth=factory.CreateDbContext([]);
        var now=new DateTimeOffset(2026,12,16,0,0,0,TimeSpan.Zero);
        var start=now.AddDays(-4);
        var v1Options=new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(growth.Database.GetConnectionString()).Options;
        await using var v1=new KafeDbContext(v1Options);
        var branch=await v1.Branches.Where(b=>v1.Set<LedgerAccount>().Any(a=>a.BranchId==b.Id&&a.Kind==LedgerAccountKind.BranchPayable&&
            v1.Set<LedgerEntry>().Any(l=>l.AccountId==a.Id))).OrderBy(b=>b.Id).FirstAsync();
        var other=new KafeUser {Id=Guid.NewGuid()};
        var regional=new KafeUser {Id=Guid.NewGuid()};
        var business=new Business {Id=Guid.NewGuid(),OwnerId=other.Id,Type=VenueType.Cafe};
        var hidden=new Branch {Id=Guid.NewGuid(),BusinessId=business.Id,CityId=branch.CityId,Name="Synthetic unassigned branch"};
        v1.AddRange(other,regional,business,hidden);await v1.SaveChangesAsync();

        var area=new LocalArea {Id=Guid.NewGuid(),CityId=branch.CityId,Kind=LocalAreaKind.Neighborhood,Name="Synthetic scope",
            Slug="fixture-"+Guid.NewGuid().ToString("N"),Enabled=true};
        var grant=new RegionalManagerScope {ManagerId=regional.Id,AreaId=area.Id,GrantedUtc=start};
        growth.AddRange(area,grant,new BranchGeoProfile {BranchId=branch.Id,CityId=branch.CityId,AreaId=area.Id});
        await growth.SaveChangesAsync();

        var read=new GrowthScopedReportReader(growth,new Fixed(now));
        var authorized=(await read.ReadAsync(regional.Id,branch.CityId,start,now)).Single();
        Equal(branch.Id,authorized.BranchId);
        var payerRows=await (from a in v1.Set<LedgerAccount>() join l in v1.Set<LedgerEntry>() on a.Id equals l.AccountId
            join d in v1.Set<LedgerDocument>() on l.DocumentId equals d.Id
            where a.BranchId==branch.Id&&a.Kind==LedgerAccountKind.BranchPayable&&d.CreatedUtc>=start&&d.CreatedUtc<now
            select new {l.Side,l.AmountRial}).ToListAsync();
        Equal(payerRows.Where(l=>l.Side==EntrySide.Credit).Sum(l=>(decimal)l.AmountRial),authorized.BranchCreditRial);
        Equal(payerRows.Where(l=>l.Side==EntrySide.Debit).Sum(l=>(decimal)l.AmountRial),authorized.BranchDebitRial);
        if(authorized.BranchCreditRial==0)throw new InvalidOperationException("The selected report should contain seeded financial activity.");
        var hiddenOwner=(await read.ReadAsync(other.Id,branch.CityId,start,now)).Single();
        Equal(hidden.Id,hiddenOwner.BranchId);
        Equal(0,(await read.ReadAsync(Guid.NewGuid(),branch.CityId,start,now)).Count);
        grant.RevokedUtc=now;
        await growth.SaveChangesAsync();
        Equal(0,(await read.ReadAsync(regional.Id,branch.CityId,start,now)).Count);
        Console.WriteLine("PASS: regional report scoped to one branch, totals matched the original ledger, foreign owner restricted, revoked grant no longer exposes results.");
    }
    private sealed class Fixed(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow()=>now; }
    private static void Equal<T>(T expected,T actual)
    {
        if(!EqualityComparer<T>.Default.Equals(expected,actual))throw new InvalidOperationException($"Expected {expected}, got {actual}");
    }
}

