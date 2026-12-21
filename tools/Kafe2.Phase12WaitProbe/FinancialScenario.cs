using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.EntityFrameworkCore;

internal static class FinancialScenario
{
    internal static async Task Run(KafeRestaurantWebDbContext db, KafeDbContext core)
    {
        var period=Guid.NewGuid();
        var from=DateTimeOffset.Parse("2025-11-21T20:30:00Z");
        var to=from.AddDays(30);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT v3.FinancePeriods(Id,PersianYear,PersianMonth,StartsUtc,EndsUtc) VALUES({period},1404,9,{from},{to})
            """);
        var report=new RestaurantFinancePeriodReader(db);
        var before=await report.ReadEstablishedMonthAsync(period);
        if(before is not {IncomeRial:0,ExpenseRial:0,WalletLiabilityRial:0})
            throw new InvalidOperationException("The control month is not clear.");
        var customer=Guid.NewGuid();
        core.Add(new KafeUser {Id=customer,UserName="phase12-finance-"+customer.ToString("N")});
        var wallet=new LedgerAccount{Id=Guid.NewGuid(),CustomerId=customer,Kind=LedgerAccountKind.CustomerWallet};
        core.Add(wallet);
        async Task<Guid> Account(LedgerAccountKind kind)
        {
            var id=await core.Set<LedgerAccount>().Where(x=>x.Kind==kind && x.CustomerId==null && x.BranchId==null)
                .Select(x=>(Guid?)x.Id).SingleOrDefaultAsync();
            if(id.HasValue) return id.Value;
            var account=new LedgerAccount{Id=Guid.NewGuid(),Kind=kind};
            core.Add(account);
            return account.Id;
        }
        var gateway=await Account(LedgerAccountKind.GatewayClearing);
        var revenue=await Account(LedgerAccountKind.PlatformRevenue);
        var cost=await Account(LedgerAccountKind.RefundExpense);
        var events=new[]{"sale","expense","customer-balance"}.Select(x=>"p12:"+period.ToString("N")+":"+x).ToArray();
        void Post(string key,Guid debit,Guid credit,long rial)
        {
            var document=new LedgerDocument{Id=Guid.NewGuid(),EventKey=key,CreatedUtc=from.AddDays(1)};
            core.Add(document);
            core.Add(new LedgerEntry{DocumentId=document.Id,LineNumber=1,AccountId=debit,AmountRial=rial,Side=EntrySide.Debit});
            core.Add(new LedgerEntry{DocumentId=document.Id,LineNumber=2,AccountId=credit,AmountRial=rial,Side=EntrySide.Credit});
        }
        Post(events[0],gateway,revenue,100_000);
        Post(events[1],cost,gateway,30_000);
        Post(events[2],gateway,wallet.Id,20_000);
        await core.SaveChangesAsync();
        var first=await report.ReadEstablishedMonthAsync(period);
        var again=await report.ReadEstablishedMonthAsync(period);
        if(first is not {IncomeRial:100_000,ExpenseRial:30_000,ProfitRial:70_000,WalletLiabilityRial:20_000} ||
           first!=again)
            throw new InvalidOperationException($"Unexpected finance totals: {first}");
        var entries=await (from l in core.Set<LedgerEntry>().AsNoTracking()
                           join d in core.Set<LedgerDocument>().AsNoTracking() on l.DocumentId equals d.Id
                           where events.Contains(d.EventKey) select l).ToListAsync();
        if(entries.Count!=6 || entries.GroupBy(x=>x.DocumentId)
                  .Any(x=>x.Sum(y=>y.Side==EntrySide.Debit?y.AmountRial:-y.AmountRial)!=0))
            throw new InvalidOperationException("Synthetic documents must balance by document.");
        Console.WriteLine("PASS: finance report computes income=100000 expense=30000 profit=70000 wallet liability=20000 (Rial), two reads identical");
        Console.WriteLine("PASS: three documents independently balance; client balance is not profit or inferred bank cash");
        Console.WriteLine("CHECKPOINT: P12 step 13 verified");
    }
}

