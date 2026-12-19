using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static class Phase12PayoutWitness
{
    internal static async Task Run(DbContextOptions<KafeDbContext> options, Guid invoiceId)
    {
        KafeDbContext Open()=>new(options);
        await using var verify=Open();
        var invoice=await verify.Set<PurchaseInvoice>().AsNoTracking().SingleAsync(i=>i.Id==invoiceId && i.State==InvoiceState.Accepted);
        var settlement=await verify.Set<SettlementRequest>().AsNoTracking().SingleAsync(s=>s.PurchaseId==invoice.PurchaseId);
        var payment=await verify.Set<PurchasePayment>().AsNoTracking().SingleAsync(p=>p.PurchaseId==invoice.PurchaseId&&!p.IsOnsiteIncrease&&p.State==PaymentState.Received);
        Need(payment.GatewayRial>0&&settlement.AmountRial>0&&settlement.AmountRial<=payment.GatewayRial,"invalid synthetic funding amount");
        var clock=new Clock(settlement.EligibleUtc.ToUniversalTime().AddMinutes(1));
        var bank=await verify.Set<LedgerAccount>().SingleOrDefaultAsync(a=>a.Kind==LedgerAccountKind.Bank);
        var gateway=await verify.Set<LedgerAccount>().SingleAsync(a=>a.Kind==LedgerAccountKind.GatewayClearing);
        if(bank is null) verify.Add(bank=new LedgerAccount{Id=Guid.NewGuid(),Kind=LedgerAccountKind.Bank});
        var funding=new LedgerDocument{Id=Guid.NewGuid(), PurchaseId=invoice.PurchaseId, EventKey="phase12-fixture-clearing:"+invoice.PurchaseId.ToString("N"), CreatedUtc=clock.GetUtcNow()};
        verify.AddRange(funding,
            new LedgerEntry{DocumentId=funding.Id,LineNumber=1,AccountId=bank.Id,Side=EntrySide.Debit,AmountRial=payment.GatewayRial},
            new LedgerEntry{DocumentId=funding.Id,LineNumber=2,AccountId=gateway.Id,Side=EntrySide.Credit,AmountRial=payment.GatewayRial});
        await verify.SaveChangesAsync();

        await using var outbound=Open();
        Need(await new SimulatedSettlementTransferWriter(outbound,clock).DispatchAsync(settlement.Id)==SettlementTransferOutcome.Sent,"synthetic payout not dispatched exactly once");
        var reply=new SyntheticPayoutEvidence(settlement.IdempotencyKey,settlement.AmountRial,SyntheticPayoutState.Paid,
            "synthetic-payout-phase12-"+settlement.Id.ToString("N"),clock.GetUtcNow());
        await using var first=Open();
        await using var second=Open();
        var receipts=await Task.WhenAll(new SimulatedSettlementTransferWriter(first,clock).ObserveInquiryAsync(settlement.Id,reply),
            new SimulatedSettlementTransferWriter(second,clock).ObserveInquiryAsync(settlement.Id,reply));
        Need(receipts.Count(x=>x==SettlementTransferOutcome.Paid)==1&&receipts.Count(x=>x==SettlementTransferOutcome.Replayed)==1,"synthetic payout replay not idempotent");
        var doc=await verify.Set<LedgerDocument>().AsNoTracking().SingleAsync(d=>d.PurchaseId==invoice.PurchaseId&&d.EventKey=="settlement-simulated-paid:"+settlement.Id.ToString("N"));
        var lines=await verify.Set<LedgerEntry>().AsNoTracking().Where(e=>e.DocumentId==doc.Id).ToArrayAsync();
        Need(lines.Length==2&&lines.Single(e=>e.Side==EntrySide.Debit).AmountRial==settlement.AmountRial&&
            lines.Single(e=>e.Side==EntrySide.Credit).AmountRial==settlement.AmountRial,"unbalanced payout journal");
        Need(await verify.Set<SettlementRequest>().AsNoTracking().CountAsync(s=>s.PurchaseId==invoice.PurchaseId&&s.State==SettlementState.Paid)==1,
            "expected one simulated paid settlement");
        Console.WriteLine("PASS: packaged browser order accepted; matching synthetic funds cleared and one balanced payout document posted despite parallel duplicate receipts. No bank calls.");
    }
    private sealed class Clock(DateTimeOffset utc):TimeProvider {public override DateTimeOffset GetUtcNow()=>utc;}
    private static void Need(bool condition,string error) {if(!condition)throw new InvalidOperationException(error);}
}
