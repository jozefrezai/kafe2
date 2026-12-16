using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static partial class GrowthSandboxUi
{
    private static readonly byte[] SponsoredRequestKey=RandomNumberGenerator.GetBytes(32);
    // The sponsored preview is one loopback process per fixture database. Serialize the last-use check
    // and booking creation within this process so a losing quote cannot leave a core table hold.
    // The coordinator still owns the durable budget guard; this is not a distributed production lock.
    private static readonly SemaphoreSlim[] SponsoredHoldGates=Enumerable.Range(0,32)
        .Select(_=>new SemaphoreSlim(1,1)).ToArray();
    internal static bool SponsoredFixtureEnabled=>Enabled&&Environment.GetEnvironmentVariable("KAFE2_TEST_SPONSORED")=="isolated"&&
        SponsoredTestCatalog.WebFixture(Environment.GetEnvironmentVariable("KAFE2_WEB_SANDBOX"));
    internal sealed record CouponHoldInput(Guid RequestId,Guid BranchId,Guid OfferId,Guid VariantId,int Quantity,
        DateTimeOffset StartsUtc,int Party,string? Coupon,long ExpectedRial,Guid? ServiceId=null,
        bool ServiceConsent=false,int? ServiceRevision=null,long? ServiceUnitRial=null);

    internal static async Task<IResult> HoldCoupon(KafeDbContext core,Guid customer,CouponHoldInput input,CancellationToken ct)
    {
        if(!SponsoredFixtureEnabled)return Results.NotFound();
        var coupon=input.Coupon?.Trim().ToUpperInvariant();
        if(input.RequestId==Guid.Empty||input.OfferId==Guid.Empty||input.ExpectedRial<=0||input.Party is <1 or >4||
            input.StartsUtc.Offset!=TimeSpan.Zero||coupon is null||!Regex.IsMatch(coupon,@"\A[A-Z0-9][A-Z0-9-]{2,31}\z"))
            return Results.BadRequest();
        var service=input.ServiceId is { } id && input.ServiceRevision is >0 && input.ServiceUnitRial is >=0 && input.ServiceConsent
            ? new SponsoredServiceIntent(id,input.ServiceConsent,input.ServiceRevision.Value,input.ServiceUnitRial.Value) : null;
        if((input.ServiceId.HasValue&&service is null)||(!input.ServiceId.HasValue&&
            (input.ServiceConsent||input.ServiceRevision.HasValue||input.ServiceUnitRial.HasValue)))return Results.BadRequest();
        var gate=SponsoredHoldGates[(int)((uint)StringComparer.Ordinal.GetHashCode(coupon)%SponsoredHoldGates.Length)];
        await gate.WaitAsync(ct);
        try
        {
            await using var model=Open(core);
            var clock=SandboxElapsedClock.Instance;
            var binding=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(input with { Coupon=coupon });
            var key=new Guid(HMACSHA256.HashData(SponsoredRequestKey,binding).AsSpan(0,16));
            // Replays must work at one-use coupon limits. This lookup is owner-bound and the stored snapshot
            // is not a payment certificate. No legacy payment ID or authentication material is returned.
            var old=await (from f in core.Set<PurchasePayment>().AsNoTracking()
                           join p in core.Set<Purchase>().AsNoTracking() on f.PurchaseId equals p.Id
                           where f.RequestKey==key&&f.RequestedById==customer&&p.PayerId==customer&&!f.IsOnsiteIncrease
                           select p.Id).SingleOrDefaultAsync(ct);
            if(old!=Guid.Empty)
            {
                var stored=await new SponsoredTestOrderReader(model,clock).FindAsync(old,customer,ct);
                if(stored is not null)return stored.CustomerDueRial==input.ExpectedRial&&stored.State==SponsoredTestOrderState.AwaitingProof?
                    Results.Ok(new{purchase=old,order=stored,replayed=true,canPay=false}):Results.Conflict(new{reason="QuoteChanged"});
            }
            var quote=await Quote(core,customer,new(input.BranchId,input.VariantId,input.Quantity,input.OfferId,input.ServiceId,input.ServiceConsent,coupon),ct);
            if(quote is not IValueHttpResult { Value:PreviewQuote preview })return quote;
            if(preview.Total!=input.ExpectedRial||preview.CouponDiscount<=0||
                (service is not null&&(preview.ServiceRevision!=service.Revision||preview.ServiceUnitRial!=service.UnitRial)))return Results.Conflict(new{reason="QuoteChanged"});
            var branch=await new PublicBranchReader(core).FindAsync(input.BranchId,ct);
            if(branch is null)return Results.NotFound();
            var campaigns=await model.Set<CouponCampaign>().AsNoTracking()
                .Where(c=>c.CityId==branch.CityId&&c.Code==coupon&&(c.BranchId==null||c.BranchId==branch.Id))
                .Select(c=>c.Id).Take(2).ToListAsync(ct);
            if(campaigns.Count!=1)return Results.Conflict(new{reason="InvalidCode"});
            await using var checkout=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>()
                .UseSqlServer(core.Database.GetConnectionString()!).Options);
            var held=await new CheckoutStarter(checkout,clock).StartAsync(customer,
                new(key,input.BranchId,input.OfferId,null,input.StartsUtc,input.Party,PurchaseKind.Preorder,0,
                    [new CheckoutItem(input.VariantId,input.Quantity)],0),ct);
            if(held.PaymentId is not {} payment)return Results.Conflict(new{reason=held.Outcome.ToString()});
            var purchase=await core.Set<PurchasePayment>().AsNoTracking().Where(p=>p.Id==payment&&p.RequestedById==customer)
                .Select(p=>p.PurchaseId).SingleOrDefaultAsync(ct);
            var result=await new SponsoredTestCheckoutCoordinator(model,clock).PrepareAsync(purchase,campaigns[0],customer,key,input.ExpectedRial,ct,service);
            if(result.Outcome is not (SponsoredTestPreparation.Prepared or SponsoredTestPreparation.Replayed))
                return Results.Conflict(new{reason=result.Outcome.ToString(),capacityMayBeHeld=true});
            var order=await new SponsoredTestOrderReader(model,clock).FindAsync(purchase,customer,ct);
            return Results.Ok(new{purchase,order,replayed=result.Outcome==SponsoredTestPreparation.Replayed,canPay=false});
        }
        finally { gate.Release(); }
    }

    // Monetary fields come entirely from the frozen fixture. Do not bind a payment or refund DTO from the browser.
    private sealed class FixtureCapture
    {
        public Guid PaymentId{get;set;} public Guid CouponHoldId{get;set;}
        public long WalletRial{get;set;} public long GatewayRial{get;set;}
        public long SiteSponsorRial{get;set;} public long BranchSponsorRial{get;set;}
        public DateTimeOffset? ProofUtc{get;set;}
    }

    internal static async Task<IResult> SimulateCouponAction(KafeDbContext core,Guid customer,Guid purchase,string action,CancellationToken ct)
    {
        if(!SponsoredFixtureEnabled)return Results.NotFound();
        if(action is not ("confirm" or "decline" or "cancel"))return Results.NotFound();
        await using var model=Open(core);
        var clock=SandboxElapsedClock.Instance;
        if(!SponsoredTestCatalog.AllowsFixtureConnection(model))return Results.NotFound();
        var reader=new SponsoredTestOrderReader(model,clock);
        var previous=await reader.FindAsync(purchase,customer,ct);
        if(previous is null)return Results.NotFound();
        string outcome;
        if(action=="cancel")
        {
            var cancellation=await new SponsoredSandboxCancellationWriter(model,clock).CancelAsync(purchase,customer,ct);
            if(cancellation.Outcome is not (SponsoredSandboxCancellationOutcome.Cancelled or SponsoredSandboxCancellationOutcome.Replayed))
                return Results.Conflict(new{reason=cancellation.Outcome.ToString()});
            outcome=cancellation.Outcome.ToString();
        }
        else
        {
            var row=await model.Database.SqlQuery<FixtureCapture>($"""
                SELECT f.PaymentId,f.CouponHoldId,f.WalletRial,f.GatewayRial,f.SiteSponsorRial,f.BranchSponsorRial,s.ProofUtc
                FROM v2.SponsoredCheckoutSnapshots f JOIN dbo.Purchases p ON p.Id=f.PurchaseId AND p.PayerId=f.CustomerId
                  LEFT JOIN v2.SponsoredSettlementSandbox s ON s.PurchaseId=p.Id
                WHERE f.PurchaseId={purchase} AND f.CustomerId={customer}
                """).SingleOrDefaultAsync(ct);
            if(row is null)return Results.NotFound();
            var confirm=action=="confirm";
            var receipt=new Guid(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes("kafe2:web-fixture-receipt:"+purchase.ToString("N"))).AsSpan(0,16));
            var evidence=new Kafe2.Application.Growth.SponsoredCaptureEvidence(purchase,customer,row.PaymentId,row.CouponHoldId,
                confirm?Kafe2.Application.Growth.SponsoredProviderStatus.Verified:Kafe2.Application.Growth.SponsoredProviderStatus.Declined,
                confirm?receipt:null,confirm?(row.ProofUtc??clock.GetUtcNow()):null,confirm?row.WalletRial:0,confirm?row.GatewayRial:0,
                row.SiteSponsorRial,row.BranchSponsorRial);
            var capture=await new SponsoredSandboxSettlementWriter(model,clock).RecordAsync(evidence,ct);
            if(capture is not (SandboxSponsorPost.Posted or SandboxSponsorPost.Replayed or SandboxSponsorPost.Released))
                return Results.Conflict(new{reason=capture.ToString()});
            outcome=capture.ToString();
        }
        var result=await reader.FindAsync(purchase,customer,ct);
        return result is null?Results.Conflict(new{reason="NeedsReview"}):
            Results.Ok(new{purchase,order=result,outcome,canPay=false,walletCredited=false});
    }

    internal static async Task<IResult> CouponHoldStatus(KafeDbContext core,Guid customer,Guid purchase,CancellationToken ct)
    {
        if(!SponsoredFixtureEnabled)return Results.NotFound();
        await using var model=Open(core);
        var view=await new SponsoredTestOrderReader(model,SandboxElapsedClock.Instance).FindAsync(purchase,customer,ct);
        return view is null ? Results.NotFound() : Results.Ok(new{purchase,order=view,canPay=false});
    }
}