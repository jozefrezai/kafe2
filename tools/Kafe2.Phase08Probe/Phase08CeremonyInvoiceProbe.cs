using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

internal static class Phase08CeremonyInvoiceProbe
{
    internal static async Task Run(Guid booking)
    {
        if(booking==Guid.Empty)throw new InvalidOperationException("Fixture booking missing");
        var factory=new KafeGrowthDesignFactory();
        await using var target=factory.CreateDbContext([]);
        var name=target.Database.GetDbConnection().Database;
        if(!System.Text.RegularExpressions.Regex.IsMatch(name,@"\AKafe2_Demo_[a-f0-9]{12}\z"))
            throw new InvalidOperationException("The ceremony must belong to a dedicated test database");
        KafeDbContext Core()=>new(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(target.Database.GetConnectionString()).Options);
        await using var core=Core();
        var purchase=await core.Set<Purchase>().AsNoTracking().SingleAsync(p=>p.BookingId==booking);
        var invoice=await core.Set<PurchaseInvoice>().AsNoTracking().SingleAsync(i=>i.PurchaseId==purchase.Id&&i.State==InvoiceState.Accepted);
        var basePayment=await core.Set<PurchasePayment>().AsNoTracking().SingleAsync(x=>x.PurchaseId==purchase.Id&&!x.IsOnsiteIncrease);
        Require(purchase.NominalRial==10_000_000&&purchase.DiscountBasisPoints==2000&&purchase.PayableRial==8_000_000&&basePayment.GatewayRial==8_000_000,
            "Frozen ceremony payment mismatch");
        Require(invoice.NominalRial==7_500_000&&invoice.FinalizedAtUtc.HasValue&&basePayment.State==PaymentState.Received,
            "The customer must accept the sample invoice first");
        var validAt=invoice.FinalizedAtUtc!.Value.AddMinutes(2);
        var out1=await new OrderFinalizationWriter(core,new Clock(validAt)).PostFinalInvoiceAsync(invoice.Id);
        Require(out1.Outcome==OrderClosingOutcome.Posted,"Could not record closing document");
        var posted=out1.DocumentId??throw new InvalidOperationException("Missing closing document");
        await using var fresh=Core();
        var replay=await new OrderFinalizationWriter(fresh,new Clock(validAt)).PostFinalInvoiceAsync(invoice.Id);
        Require(replay.Outcome==OrderClosingOutcome.Replayed&&replay.DocumentId==posted,"Duplicate closing");
        var rows=await (from line in fresh.Set<LedgerEntry>().AsNoTracking()
                         join acc in fresh.Set<LedgerAccount>() on line.AccountId equals acc.Id
                         where line.DocumentId==posted
                         select new {line.AmountRial,line.Side,acc.Kind}).ToListAsync();
        Require(rows.Where(x=>x.Side==EntrySide.Debit).Sum(x=>x.AmountRial)==8_000_000&&
            rows.Where(x=>x.Side==EntrySide.Credit).Sum(x=>x.AmountRial)==8_000_000,"Unbalanced ceremony");
        Require(rows.Where(x=>x.Side==EntrySide.Credit&&x.Kind is LedgerAccountKind.PlatformRevenue or LedgerAccountKind.BranchPayable)
            .Sum(x=>x.AmountRial)==6_000_000,"Consumed payable net mismatch");
        Require(rows.Single(x=>x.Side==EntrySide.Credit&&x.Kind==LedgerAccountKind.CustomerWallet).AmountRial==2_000_000,
            "Unused payment was not returned to the sample wallet");
        var wallet=await new CustomerWalletReader(fresh).ReadAsync(purchase.PayerId);
        Require(wallet?.BalanceRial==2_000_000,"Customer wallet result not visible");
        Require(await fresh.Set<LedgerDocument>().CountAsync(d=>d.PurchaseId==purchase.Id)==2,"Unexpected duplicate treasury posting");
        Console.WriteLine("PASS ceremony: nominal 10000000 rial, one simulated 8000000 rial payment, accepted consumption invoice 7500000 rial, final net consumed 6000000 rial, sample wallet return 2000000 rial, balanced single closing document; replay unchanged.");
    }
    private sealed class Clock(DateTimeOffset t):TimeProvider {public override DateTimeOffset GetUtcNow()=>t;}
    private static void Require(bool truth,string message){if(!truth)throw new InvalidOperationException(message);}
}
