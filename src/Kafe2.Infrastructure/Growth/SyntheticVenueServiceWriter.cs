using System.Data;
using Kafe2.Domain.Trading;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

public enum SyntheticVenueServiceOutcome { Disabled, Missing, Forbidden, Ineligible, QuoteChanged, Capacity, Replayed, Selected }
public sealed record SyntheticVenueServiceResult(SyntheticVenueServiceOutcome Outcome,Guid? SelectionId=null,long? UnitPriceRial=null,int? Revision=null);

/// <summary>Isolated additional-service selection. Records explicit consent; it does not change or charge a V1 purchase.</summary>
public sealed class SyntheticVenueServiceWriter(KafeGrowthDbContext db,TimeProvider clock)
{
    private sealed class OrderBasis
    {
        public Guid BuyerId { get; set; }
        public Guid BranchId { get; set; }
        public DateTimeOffset StartsUtc { get; set; }
        public DateTimeOffset? HoldExpiresUtc { get; set; }
        public int State { get; set; }
    }

    public async Task<SyntheticVenueServiceResult> SelectAsync(Guid purchaseId,Guid serviceId,Guid authenticatedCustomer,
        Guid consentRequestId,bool explicitlyAccepted,int expectedRevision,long expectedUnitRial,int quantity,CancellationToken ct=default)
    {
        if(!Allowed())return new(SyntheticVenueServiceOutcome.Disabled);
        if(new[]{purchaseId,serviceId,authenticatedCustomer,consentRequestId}.Any(g=>g==Guid.Empty)||
            !explicitlyAccepted||expectedRevision<=0||expectedUnitRial<0||quantity is <1 or >100)
            return new(SyntheticVenueServiceOutcome.Ineligible);
        if(db.Database.CurrentTransaction is not null||db.ChangeTracker.Entries().Any())throw new InvalidOperationException("Use a fresh growth context.");
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        var result=await SelectInTransactionAsync(purchaseId,serviceId,authenticatedCustomer,consentRequestId,explicitlyAccepted,expectedRevision,expectedUnitRial,quantity,ct);
        if(result.Outcome==SyntheticVenueServiceOutcome.Selected)await tx.CommitAsync(ct);
        return result;
    }

    internal async Task<SyntheticVenueServiceResult> SelectInTransactionAsync(Guid purchaseId,Guid serviceId,Guid authenticatedCustomer,
        Guid consentRequestId,bool explicitlyAccepted,int expectedRevision,long expectedUnitRial,int quantity,CancellationToken ct)
    {
        if(!Allowed()||db.Database.CurrentTransaction is null||db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Select only inside an isolated transaction with a fresh tracker.");
        if(new[]{purchaseId,serviceId,authenticatedCustomer,consentRequestId}.Any(g=>g==Guid.Empty)||
            !explicitlyAccepted||expectedRevision<=0||expectedUnitRial<0||quantity is <1 or >100)
            return new(SyntheticVenueServiceOutcome.Ineligible);
        var order=await db.Database.SqlQuery<OrderBasis>($"""
            SELECT p.PayerId AS BuyerId,p.BranchId,b.StartsUtc,b.HoldExpiresUtc,b.State
            FROM dbo.Purchases p WITH (UPDLOCK,HOLDLOCK) JOIN dbo.Bookings b ON b.Id=p.BookingId WHERE p.Id={purchaseId}
            """).SingleOrDefaultAsync(ct);
        if(order is null)return new(SyntheticVenueServiceOutcome.Missing);
        if(order.BuyerId!=authenticatedCustomer)return new(SyntheticVenueServiceOutcome.Forbidden);
        var locked=await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM v2.OptionalVenueServices WITH (UPDLOCK,HOLDLOCK) WHERE Id={serviceId}
            """).SingleOrDefaultAsync(ct);
        if(locked!=serviceId)return new(SyntheticVenueServiceOutcome.Missing);
        var service=await db.Set<OptionalVenueService>().AsNoTracking().SingleAsync(s=>s.Id==serviceId,ct);
        if(service.BranchId!=order.BranchId)return new(SyntheticVenueServiceOutcome.Forbidden);
        var previous=await (from s in db.Set<OptionalServiceSelection>().AsNoTracking()
            join t in db.Set<OptionalServiceTerms>().AsNoTracking() on s.TermsId equals t.Id
            where s.PurchaseId==purchaseId&&s.ServiceId==serviceId&&s.ConsentRequestId==consentRequestId
            select new{s.Id,s.Quantity,s.UnitPriceRial,t.Revision}).SingleOrDefaultAsync(ct);
        if(previous is not null)return previous.Quantity==quantity&&previous.UnitPriceRial==expectedUnitRial&&previous.Revision==expectedRevision
            ?new(SyntheticVenueServiceOutcome.Replayed,previous.Id,previous.UnitPriceRial,previous.Revision):new(SyntheticVenueServiceOutcome.QuoteChanged);
        // A coupon reservation already priced the selected services. Keep exact replays intact,
        // but do not append another service to a reserved or frozen synthetic checkout.
        if(await db.Set<CouponReservation>().AsNoTracking()
            .AnyAsync(x=>x.PurchaseId==purchaseId&&x.State!=CouponReservationState.Released,ct))
            return new(SyntheticVenueServiceOutcome.QuoteChanged);
        if(await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM v2.SponsoredCheckoutSnapshots WHERE PurchaseId={purchaseId}
            """).SingleAsync(ct)!=0)
            return new(SyntheticVenueServiceOutcome.QuoteChanged);
        if(!service.Enabled||!await db.FeatureActivations.AsNoTracking().AnyAsync(f=>f.Feature==GrowthFeature.OptionalServices&&f.Enabled,ct))
            return new(SyntheticVenueServiceOutcome.Disabled);
        var now=clock.GetUtcNow();
        if(order.State!=(int)BookingState.Held||order.HoldExpiresUtc is not { } expiration||expiration<=now||order.StartsUtc<=now)
            return new(SyntheticVenueServiceOutcome.Ineligible);
        var terms=await db.Set<OptionalServiceTerms>().AsNoTracking().Where(t=>t.ServiceId==serviceId&&t.EffectiveFromUtc<=now&&
            (t.EffectiveUntilUtc==null||t.EffectiveUntilUtc>now)).Take(2).ToListAsync(ct);
        if(terms.Count!=1)return new(SyntheticVenueServiceOutcome.Ineligible);
        var current=terms[0];
        if(current.PriceRial!=expectedUnitRial||current.Revision!=expectedRevision)
            return new(SyntheticVenueServiceOutcome.QuoteChanged,UnitPriceRial:current.PriceRial,Revision:current.Revision);
        if(order.StartsUtc-now<TimeSpan.FromMinutes(current.MinimumLeadMinutes))return new(SyntheticVenueServiceOutcome.Ineligible);
        var reserved=await db.Database.SqlQuery<long>($"""
            SELECT COALESCE(SUM(CONVERT(bigint,s.Quantity)),0) AS [Value]
            FROM v2.OptionalServiceSelections s JOIN dbo.Purchases p ON p.Id=s.PurchaseId JOIN dbo.Bookings b ON b.Id=p.BookingId
            WHERE s.ServiceId={serviceId} AND s.StartsUtc={order.StartsUtc} AND
                ((b.State={(int)BookingState.Held} AND b.HoldExpiresUtc>{now}) OR b.State IN({(int)BookingState.Confirmed},{(int)BookingState.Arrived}))
            """).SingleAsync(ct);
        if(reserved+quantity>current.CapacityPerWindow)return new(SyntheticVenueServiceOutcome.Capacity);
        var selected=new OptionalServiceSelection {Id=Guid.NewGuid(),CustomerId=authenticatedCustomer,PurchaseId=purchaseId,
            ServiceId=serviceId,TermsId=current.Id,ConsentRequestId=consentRequestId,ConsentVersion=1,
            AcceptedUtc=now,StartsUtc=order.StartsUtc,Quantity=quantity,UnitPriceRial=current.PriceRial};
        db.Add(selected);
        await db.SaveChangesAsync(ct);
        return new(SyntheticVenueServiceOutcome.Selected,selected.Id,current.PriceRial,current.Revision);
    }

    private bool Allowed()
    {
        if(!OperatingSystem.IsWindows()||!db.Database.IsSqlServer()||db.Database.GetDbConnection() is not SqlConnection c)return false;
        var x=new SqlConnectionStringBuilder(c.ConnectionString);
        return x.IntegratedSecurity&&x.DataSource.Equals(@"(localdb)\MSSQLLocalDB",StringComparison.OrdinalIgnoreCase)&&
            string.IsNullOrEmpty(x.AttachDBFilename)&&System.Text.RegularExpressions.Regex.IsMatch(x.InitialCatalog,@"\AKafe2_(?:Demo|Test_Phase01)_[a-f0-9]{12}\z");
    }
}

