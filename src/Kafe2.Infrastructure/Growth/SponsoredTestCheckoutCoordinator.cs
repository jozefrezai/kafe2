using System.Data;
using System.Text.RegularExpressions;
using Kafe2.Application.Growth;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

public sealed record SponsoredServiceIntent(Guid ServiceId,bool Consent,int Revision,long UnitRial); 
public enum SponsoredTestPreparation { Disabled, Unavailable, Changed, ExpiredOrFinalized, Prepared, Replayed }
public sealed record SponsoredTestPreparationResult(SponsoredTestPreparation Outcome,SponsoredFunding? Funding=null);

/// <summary>Atomically stores the reserved test coupon and frozen test amount. Never creates a gateway attempt.</summary>
public sealed class SponsoredTestCheckoutCoordinator(KafeGrowthDbContext db,TimeProvider clock)
{
    public async Task<SponsoredTestPreparationResult> PrepareAsync(Guid purchase,Guid campaign,Guid authenticatedCustomer,Guid requestId,
        long displayedCustomerDue,CancellationToken ct=default,SponsoredServiceIntent? service=null)
    {
        if(!Allowed())return new(SponsoredTestPreparation.Disabled);
        if(purchase==Guid.Empty||campaign==Guid.Empty||authenticatedCustomer==Guid.Empty||requestId==Guid.Empty||displayedCustomerDue<=0)
            return new(SponsoredTestPreparation.Unavailable);
        if(db.Database.CurrentTransaction is not null||db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh isolated sponsored checkout context.");
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        try
        {
            if(service is not null)
            {
                var selected=await new SyntheticVenueServiceWriter(db,clock).SelectInTransactionAsync(purchase,service.ServiceId,
                    authenticatedCustomer,requestId,service.Consent,service.Revision,service.UnitRial,1,ct);
                if(selected.Outcome==SyntheticVenueServiceOutcome.QuoteChanged)return new(SponsoredTestPreparation.Changed);
                if(selected.Outcome is not (SyntheticVenueServiceOutcome.Selected or SyntheticVenueServiceOutcome.Replayed))
                    return new(SponsoredTestPreparation.Unavailable);
                db.ChangeTracker.Clear();
            }
            var held=await new SyntheticCouponHoldWriter(db,clock).ReserveInTransactionAsync(campaign,purchase,authenticatedCustomer,requestId,ct);
            if(held.Outcome is not (SyntheticCouponOutcome.Held or SyntheticCouponOutcome.Replayed)||held.ReservationId is not {} id)
                return new(SponsoredTestPreparation.Unavailable);
            db.ChangeTracker.Clear();
            var frozen=await new SponsoredCheckoutSnapshotWriter(db,clock).FreezeInTransactionAsync(purchase,id,authenticatedCustomer,ct);
            if(frozen.Outcome is not (SponsoredFreezeOutcome.Ready or SponsoredFreezeOutcome.Replayed)||frozen.Funding is not {} funding)
                return new(SponsoredTestPreparation.Unavailable);
            var view=await new SponsoredTestOrderReader(db,clock).FindAsync(purchase,authenticatedCustomer,ct);
            if(view?.State!=SponsoredTestOrderState.AwaitingProof)return new(SponsoredTestPreparation.ExpiredOrFinalized);
            // The displayed amount is only an optimistic check. The plan comes from the DB and its rules.
            if(displayedCustomerDue!=funding.CustomerDue)return new(SponsoredTestPreparation.Changed);
            await tx.CommitAsync(ct);
            return new(frozen.Outcome==SponsoredFreezeOutcome.Replayed?SponsoredTestPreparation.Replayed:SponsoredTestPreparation.Prepared,funding);
        }
        finally { db.ChangeTracker.Clear(); }
    }

    private bool Allowed()=>db.Database.IsSqlServer()&&db.Database.GetDbConnection() is SqlConnection c&&SponsoredTestCatalog.Allows(c);
}