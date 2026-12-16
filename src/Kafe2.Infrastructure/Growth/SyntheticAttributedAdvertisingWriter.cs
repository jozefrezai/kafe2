using System.Data;
using Kafe2.Application.Growth;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

/// <summary>Local-only attributed-sale proof; no advertiser balance or V1 payment is edited.</summary>
public sealed class SyntheticAttributedAdvertisingWriter(KafeGrowthDbContext db)
{
    public Task<SyntheticAdBillResult> RecordClickAsync(Guid pendingEventId,bool providerValidated,CancellationToken ct=default)=>
        Write(pendingEventId,null,null,providerValidated,ct);

    public Task<SyntheticAdBillResult> RecordSaleAsync(Guid pendingEventId,Guid validatedClickId,Guid purchaseClosedOutboxId,CancellationToken ct=default)=>
        Write(pendingEventId,validatedClickId,purchaseClosedOutboxId,true,ct);

    private async Task<SyntheticAdBillResult> Write(Guid eventId,Guid? clickId,Guid? outboxId,bool valid,CancellationToken ct)
    {
        if(!Allowed())return new(SyntheticAdBillOutcome.Disabled);
        if(eventId==Guid.Empty||clickId==Guid.Empty||outboxId==Guid.Empty)return new(SyntheticAdBillOutcome.Missing);
        if(db.Database.CurrentTransaction is not null||db.ChangeTracker.Entries().Any())throw new InvalidOperationException("Use a fresh growth context.");
        var flightId=await db.Set<AdvertisingEvent>().AsNoTracking().Where(e=>e.Id==eventId).Select(e=>e.FlightId).SingleOrDefaultAsync(ct);
        if(flightId==Guid.Empty)return new(SyntheticAdBillOutcome.Missing);
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        var locked=await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM v2.AdvertisingFlights WITH (UPDLOCK,HOLDLOCK) WHERE Id={flightId}
            """).SingleOrDefaultAsync(ct);
        if(locked!=flightId)return new(SyntheticAdBillOutcome.Missing);
        var e=await db.Set<AdvertisingEvent>().SingleAsync(x=>x.Id==eventId,ct);
        if(e.Validation!=AdvertisingValidation.Pending)return new(SyntheticAdBillOutcome.Replay,e.BillableRial);
        var flight=await db.Set<AdvertisingFlight>().SingleAsync(x=>x.Id==flightId,ct);
        var policy=await db.Set<AdvertisingTariff>().AsNoTracking().SingleAsync(t=>t.Id==flight.TariffId,ct);
        if(policy.Billing!=AdvertisingBilling.Purchase)return new(SyntheticAdBillOutcome.Unverified);
        if(!flight.Enabled||!await db.FeatureActivations.AsNoTracking().AnyAsync(f=>f.Feature==GrowthFeature.Advertising&&f.Enabled&&f.ChangedUtc<=e.SeenUtc,ct))
            return new(SyntheticAdBillOutcome.Disabled);
        if(e.SeenUtc<flight.StartsUtc||e.SeenUtc>=flight.EndsUtc||e.SeenUtc<policy.EffectiveFromUtc||
            policy.EffectiveUntilUtc is { } end&&e.SeenUtc>=end)return new(SyntheticAdBillOutcome.OutsideWindow);
        if(clickId is null)
        {
            if(e.PurchaseId is not null)return new(SyntheticAdBillOutcome.Unverified);
            e.Validation=valid?AdvertisingValidation.Valid:AdvertisingValidation.Invalid;
            e.ValidationReason=valid?"verified-attribution-click":"provider-validation-rejected";
            await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
            return new(valid?SyntheticAdBillOutcome.RecordedWithoutCharge:SyntheticAdBillOutcome.Unverified);
        }
        if(e.PurchaseId is not { } purchase||outboxId is null)return new(SyntheticAdBillOutcome.Unverified);
        var click=await db.Set<AdvertisingEvent>().AsNoTracking().SingleOrDefaultAsync(x=>x.Id==clickId&&
            x.FlightId==flightId&&x.PurchaseId==null&&x.Validation==AdvertisingValidation.Valid&&x.ValidationReason=="verified-attribution-click",ct);
        if(click is null)return new(SyntheticAdBillOutcome.Unverified);
        // Link the conversion to a persisted V1 closing event and invoice in the advertised outlet.
        var receipt=await db.Database.SqlQuery<int>($"""
            SELECT CASE WHEN EXISTS(
              SELECT 1 FROM dbo.OutboxEvents o JOIN dbo.Purchases p ON p.Id={purchase}
              JOIN dbo.PurchaseInvoices i ON i.Id=TRY_CONVERT(uniqueidentifier,JSON_VALUE(o.PayloadJson,'$.InvoiceId'))
                    AND i.PurchaseId=p.Id AND i.State=2 AND i.FinalizedAtUtc IS NOT NULL
              JOIN dbo.LedgerDocuments d ON d.Id=TRY_CONVERT(uniqueidentifier,JSON_VALUE(o.PayloadJson,'$.DocumentId'))
                    AND d.PurchaseId=p.Id AND d.EventKey=CONCAT('invoice:close:',LOWER(REPLACE(CONVERT(varchar(36),i.Id),'-','')))
              WHERE o.Id={outboxId} AND o.ContractName='order-finance-closed' AND o.ContractVersion=1 AND
                    o.OccurredUtc={e.SeenUtc} AND p.BranchId={flight.BranchId} AND NOT EXISTS(
                       SELECT 1 FROM dbo.PurchaseCases c WHERE c.PurchaseId=p.Id AND c.Kind=2 AND c.State=0)
            ) THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(ct);
        if(receipt!=1)return new(SyntheticAdBillOutcome.Unverified);
        var prior=await db.Set<AdvertisingEvent>().AsNoTracking().SingleOrDefaultAsync(x=>x.FlightId==flightId&&x.PurchaseId==purchase&&
            x.Validation==AdvertisingValidation.Valid&&x.BillableRial>0,ct);
        if(prior is not null)return new(SyntheticAdBillOutcome.Replay,prior.BillableRial);
        var quote=GrowthPromotionPolicy.QuoteAdvertising(new AdChargeInput(true,true,false,AdRateKind.Purchase,policy.UnitPriceRial,
            0,1,flight.BudgetRial-flight.SpentRial,e.SeenUtc,flight.StartsUtc,flight.EndsUtc,click.SeenUtc,policy.AttributionMinutes));
        if(quote.Outcome==CampaignOutcome.Budget)return new(SyntheticAdBillOutcome.Budget);
        if(quote.Outcome!=CampaignOutcome.Accepted)return new(SyntheticAdBillOutcome.Unverified);
        e.Validation=AdvertisingValidation.Valid;
        e.ValidationReason="verified-attribution-purchase";
        e.BillableRial=quote.Rial;
        flight.SpentRial=checked(flight.SpentRial+quote.Rial);
        await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
        return new(SyntheticAdBillOutcome.Charged,quote.Rial);
    }

    private bool Allowed()
    {
        if(!OperatingSystem.IsWindows()||!db.Database.IsSqlServer()||db.Database.GetDbConnection() is not SqlConnection c)return false;
        var x=new SqlConnectionStringBuilder(c.ConnectionString);
        return x.IntegratedSecurity&&x.DataSource.Equals(@"(localdb)\MSSQLLocalDB",StringComparison.OrdinalIgnoreCase)&&
            string.IsNullOrEmpty(x.AttachDBFilename)&&System.Text.RegularExpressions.Regex.IsMatch(x.InitialCatalog,@"\AKafe2_(?:Demo|Test_Phase01)_[a-f0-9]{12}\z");
    }
}

