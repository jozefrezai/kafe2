using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.EntityFrameworkCore;

internal static class RewardRecoveryScenario
{
    private const string ProgramCode="phase12-finance-reward-recovery";
    private sealed record Sale(Guid EventId,Guid PurchaseId,Guid BranchId,Guid CustomerId,Guid CloseId,
        Guid PaymentId,DateTimeOffset ClosedUtc,long TotalRial,long ShareRial);

    internal static async Task Run(KafeRestaurantWebDbContext v3,KafeDbContext core,bool restored)
    {
        var connection=core.Database.GetConnectionString();
        KafeGrowthDbContext Open()=>new(new DbContextOptionsBuilder<KafeGrowthDbContext>().UseSqlServer(connection,
            x=>x.MigrationsHistoryTable("__KafeV2MigrationsHistory","dbo")).Options);
        await using var g=Open();
        var sale=(await v3.Database.SqlQueryRaw<Sale>("""
            SELECT TOP(1) e.Id EventId,p.Id PurchaseId,p.BranchId,b.CustomerId,d.Id CloseId,pp.Id PaymentId,e.OccurredUtc ClosedUtc,
              deb.AmountRial TotalRial,cred.AmountRial ShareRial
            FROM dbo.OutboxEvents e JOIN dbo.LedgerDocuments d ON d.Id=TRY_CONVERT(uniqueidentifier,JSON_VALUE(e.PayloadJson,'$.DocumentId'))
            JOIN dbo.Purchases p ON p.Id=d.PurchaseId JOIN dbo.Bookings b ON b.Id=p.BookingId
            JOIN dbo.PurchasePayments pp ON pp.PurchaseId=p.Id AND pp.IsOnsiteIncrease=0 AND pp.State=3
            JOIN dbo.LedgerEntries deb ON deb.DocumentId=d.Id AND deb.Side=1
            JOIN dbo.LedgerAccounts src ON src.Id=deb.AccountId AND src.Kind=8
            JOIN dbo.LedgerEntries cred ON cred.DocumentId=d.Id AND cred.Side=2 AND cred.AmountRial>=2
            JOIN dbo.LedgerAccounts dest ON dest.Id=cred.AccountId AND dest.Kind=5 AND dest.BranchId=p.BranchId
            WHERE e.ContractName='order-finance-closed' AND pp.GatewayRial>=deb.AmountRial/2 AND deb.AmountRial>=4
            AND NOT EXISTS(SELECT 1 FROM dbo.PurchaseCases c WHERE c.PurchaseId=p.Id AND c.Kind=2 AND c.State=0)
            ORDER BY e.OccurredUtc,e.Id
            """).ToListAsync()).Single();
        var clock=new Frozen(sale.ClosedUtc.AddHours(1));
        var effective=clock.GetUtcNow();
        var code=$"fixture:phase12:reward-refund:{sale.PurchaseId:N}";
        RewardProgram program;
        if(!restored)
        {
            await FinancialScenario.Run(v3,core);
            program=new RewardProgram{Id=Guid.NewGuid(),Code=ProgramCode,Kind=RewardProgramKind.BranchClub,BranchId=sale.BranchId,Enabled=true};
            g.AddRange(program,new RewardPolicyVersion{Id=Guid.NewGuid(),ProgramId=program.Id,Revision=1,FundingSource=RewardFundingSource.Branch,
                FixedAwardRial=sale.ShareRial,GiftLifetimeDays=10,EffectiveFromUtc=sale.ClosedUtc.AddDays(-1)});
            var enabled=await g.FeatureActivations.SingleAsync(x=>x.Feature==GrowthFeature.BranchClub);
            enabled.Enabled=true;enabled.Revision++;enabled.ChangedUtc=sale.ClosedUtc;enabled.ChangedByUserId=sale.CustomerId;
            await g.SaveChangesAsync();
            var expense=await core.Set<LedgerAccount>().SingleAsync(x=>x.Kind==LedgerAccountKind.RefundExpense);
            var wallet=await core.Set<LedgerAccount>().SingleOrDefaultAsync(x=>x.Kind==LedgerAccountKind.CustomerWallet && x.CustomerId==sale.CustomerId);
            if(wallet is null)core.Add(wallet=new LedgerAccount{Id=Guid.NewGuid(),CustomerId=sale.CustomerId,Kind=LedgerAccountKind.CustomerWallet});
            var amount=sale.TotalRial/2;
            var refund=new LedgerDocument{Id=Guid.NewGuid(),EventKey=code,PurchaseId=sale.PurchaseId,AdjustsDocumentId=sale.CloseId,CreatedUtc=effective};
            core.AddRange(refund,new LedgerEntry{DocumentId=refund.Id,LineNumber=1,AccountId=expense.Id,AmountRial=amount,Side=EntrySide.Debit},
                new LedgerEntry{DocumentId=refund.Id,LineNumber=2,AccountId=wallet.Id,AmountRial=amount,Side=EntrySide.Credit},
                new PaymentRefund{Id=Guid.NewGuid(),DocumentId=refund.Id,PaymentId=sale.PaymentId,AmountRial=amount,Source=FundingSource.Gateway,EventKey=code,BeneficiaryWalletId=wallet.Id});
            await core.SaveChangesAsync();
        }
        else program=await g.Set<RewardProgram>().AsNoTracking().SingleAsync(p=>p.Code==ProgramCode);
        var refundId=await core.Set<LedgerDocument>().Where(d=>d.EventKey==code).Select(d=>d.Id).SingleAsync();
        var period=(await v3.Database.SqlQueryRaw<Guid>("SELECT Id AS [Value] FROM v3.FinancePeriods WHERE PersianYear=1404 AND PersianMonth=9").ToListAsync()).Single();
        var report=new RestaurantFinancePeriodReader(v3);
        var before=await report.ReadEstablishedMonthAsync(period);
        var beforeWallet=(await new CustomerWalletReader(core).ReadAsync(sale.CustomerId))!.BalanceRial;
        var beforeDocs=await core.Set<LedgerDocument>().CountAsync();
        async Task<ClubGrantResult> Grant(){await using var w=Open();return await new SyntheticGlobalClubGrantWriter(w).ApplyBranchAsync(sale.EventId,program.Id);}
        var grants=await Task.WhenAll(Grant(),Grant());
        Verify(grants.Count(x=>x.Outcome==ClubGrantOutcome.Granted)==(restored?0:1) &&
            grants.Count(x=>x.Outcome==ClubGrantOutcome.AlreadyGranted)==(restored?2:1),"reward issuance has one winner and replays never credit again");
        var gift=await g.Set<GiftCredit>().AsNoTracking().SingleAsync(x=>x.ProgramId==program.Id);
        async Task<SyntheticGiftCorrectionResult> Reconcile(){await using var w=Open();return await new SyntheticGiftAwardCorrectionWriter(w,clock).ReconcileAsync(gift.Id,refundId);}
        var fixes=await Task.WhenAll(Reconcile(),Reconcile());
        var expected=(long)(((System.Numerics.BigInteger)sale.ShareRial*(sale.TotalRial/2)+sale.TotalRial/2)/sale.TotalRial);
        Verify(fixes.Count(x=>x.Outcome==SyntheticGiftCorrectionOutcome.Corrected && x.ReversedRial==expected)==(restored?0:1) &&
            fixes.Count(x=>x.Outcome==SyntheticGiftCorrectionOutcome.Replayed && x.ReversedRial==expected)==(restored?2:1),"verified correction reverses promotional balance once, including restore replay");
        var endGift=await g.Set<GiftCredit>().AsNoTracking().SingleAsync(x=>x.Id==gift.Id);
        Verify(endGift.IssuedRial==sale.ShareRial && endGift.AvailableRial==sale.ShareRial-expected &&
            await g.Set<GiftCreditMovement>().CountAsync(x=>x.CreditId==gift.Id && x.Kind==GiftMovementKind.Revoke)==1,
            "issued amount is immutable and exactly one correction movement exists");
        var after=await report.ReadEstablishedMonthAsync(period);
        Verify(before==after && after is {IncomeRial:100_000,ExpenseRial:30_000,ProfitRial:70_000,WalletLiabilityRial:20_000} &&
            beforeWallet==(await new CustomerWalletReader(core).ReadAsync(sale.CustomerId))!.BalanceRial &&
            beforeDocs==await core.Set<LedgerDocument>().CountAsync(),"paid wallet, finance report and ledger-document count are unchanged by reward replay");
        Console.WriteLine($"FINGERPRINT|{period:N}|{gift.Id:N}|{endGift.IssuedRial}|{endGift.AvailableRial}|{refundId:N}|{beforeDocs}|{beforeWallet}");
        Console.WriteLine(restored?"CHECKPOINT: P12 restored rewards verified":"CHECKPOINT: P12 source rewards verified");
    }
    private static void Verify(bool ok,string name)
    {if(!ok)throw new InvalidOperationException("FAIL: "+name);Console.WriteLine("PASS: "+name);}
}

