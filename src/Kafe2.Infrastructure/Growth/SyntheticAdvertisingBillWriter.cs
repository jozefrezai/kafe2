using System.Data;
using Kafe2.Application.Growth;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

public enum SyntheticAdBillOutcome { Disabled, Missing, Unverified, Replay, OutsideWindow, Budget, RecordedWithoutCharge, Charged }
public sealed record SyntheticAdBillResult(SyntheticAdBillOutcome Outcome,long Rial=0);

/// <summary>Local-only billing proof. Validation comes from the internal event pipeline, never from a browser.</summary>
public sealed class SyntheticAdvertisingBillWriter(KafeGrowthDbContext db)
{
    public async Task<SyntheticAdBillResult> RecordValidatedAsync(Guid eventId,bool validated,CancellationToken ct=default)
    {
        if(!Allowed())return new(SyntheticAdBillOutcome.Disabled);
        if(eventId==Guid.Empty)return new(SyntheticAdBillOutcome.Missing);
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
        var feature=await db.FeatureActivations.AsNoTracking().SingleAsync(f=>f.Feature==GrowthFeature.Advertising,ct);
        var flight=await db.Set<AdvertisingFlight>().SingleAsync(x=>x.Id==flightId,ct);
        if(!feature.Enabled||!flight.Enabled)return new(SyntheticAdBillOutcome.Disabled);
        var tariff=await db.Set<AdvertisingTariff>().AsNoTracking().SingleAsync(x=>x.Id==flight.TariffId,ct);
        if(feature.ChangedUtc is null||e.SeenUtc<feature.ChangedUtc||e.SeenUtc<tariff.EffectiveFromUtc||
            tariff.EffectiveUntilUtc is { } end&&e.SeenUtc>=end)return new(SyntheticAdBillOutcome.OutsideWindow);
        if(!validated)
        {
            e.Validation=AdvertisingValidation.Invalid;
            e.ValidationReason="provider-validation-rejected";
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return new(SyntheticAdBillOutcome.Unverified);
        }
        // Sale attribution requires a verified click and finalized invoice. Do not infer it from a purchase ID.
        if(tariff.Billing==AdvertisingBilling.Purchase)return new(SyntheticAdBillOutcome.Unverified);
        var prior=tariff.Billing==AdvertisingBilling.ImpressionsPerThousand
            ?await db.Set<AdvertisingEvent>().LongCountAsync(x=>x.FlightId==flightId&&x.Validation==AdvertisingValidation.Valid,ct):0;
        var quote=GrowthPromotionPolicy.QuoteAdvertising(new AdChargeInput(true,true,false,(AdRateKind)(int)tariff.Billing,
            tariff.UnitPriceRial,prior,1,flight.BudgetRial-flight.SpentRial,e.SeenUtc,flight.StartsUtc,flight.EndsUtc,null,tariff.AttributionMinutes));
        if(quote.Outcome==CampaignOutcome.Budget)return new(SyntheticAdBillOutcome.Budget);
        if(quote.Outcome==CampaignOutcome.TimeClosed)return new(SyntheticAdBillOutcome.OutsideWindow);
        if(quote.Outcome is not (CampaignOutcome.Accepted or CampaignOutcome.NoCharge))return new(SyntheticAdBillOutcome.Unverified);
        e.Validation=AdvertisingValidation.Valid;
        e.ValidationReason="internal-validation-accepted";
        e.BillableRial=quote.Rial;
        flight.SpentRial=checked(flight.SpentRial+quote.Rial);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(quote.Rial>0?SyntheticAdBillOutcome.Charged:SyntheticAdBillOutcome.RecordedWithoutCharge,quote.Rial);
    }

    private bool Allowed()
    {
        if(!OperatingSystem.IsWindows()||!db.Database.IsSqlServer()||db.Database.GetDbConnection() is not SqlConnection c)return false;
        var x=new SqlConnectionStringBuilder(c.ConnectionString);
        return x.IntegratedSecurity&&x.DataSource.Equals(@"(localdb)\MSSQLLocalDB",StringComparison.OrdinalIgnoreCase)&&
            string.IsNullOrEmpty(x.AttachDBFilename)&&System.Text.RegularExpressions.Regex.IsMatch(x.InitialCatalog,@"\AKafe2_(?:Demo|Test_Phase01)_[a-f0-9]{12}\z");
    }
}

