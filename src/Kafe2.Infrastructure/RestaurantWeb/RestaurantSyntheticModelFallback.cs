using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public enum SyntheticSuggestionState { Compared, NoVerifiedOffer, Handoff, BudgetExceeded, Duplicate, Invalid, Advised }
public sealed record SyntheticCandidate(Guid Id,string ProviderCode,string ModelCode,long MaxRialPerCall,int Priority);
public sealed record SyntheticReply(string? Choice,int Units,long Rial);
public sealed record SyntheticSuggestionResult(SyntheticSuggestionState State,IReadOnlyList<ModelOfferFact> Offers);

public sealed record SandboxOwnerDraft(SyntheticSuggestionState State,RestaurantDraftReview? Review);

public interface IRestaurantSyntheticAdapter
{
    Task<SyntheticReply> TryAsync(SyntheticCandidate candidate,CancellationToken ct);
}

/// <summary>Local integration exercise. No model vendor, credentials, personal data or network transport.</summary>
public sealed class RestaurantSyntheticModelFallback(KafeRestaurantWebDbContext v3,KafeDbContext core,TimeProvider clock,
    TrustedModelBudget budget,IRestaurantSyntheticAdapter adapter)
{
    public Task<SyntheticSuggestionResult> TryNaturalDiscoveryAsync(Guid branch,Guid requestId,string? phrase,
        Guid city,DateOnly date,DateTimeOffset startsUtc,long creditRial,CancellationToken ct=default)
    {
        SyntheticModelBudget.RequireFixture(v3);
        var intent=new RestaurantPurchaseGuide(core,clock).ParseIntent(phrase,city,date,startsUtc,creditRial);
        return intent is null
            ? Task.FromResult(new SyntheticSuggestionResult(SyntheticSuggestionState.Invalid,[]))
            : CompareCoreAsync(branch,requestId,intent,preferFree:true,permitPaid:false,ct);
    }


    public Task<SyntheticSuggestionResult> TryCompareAsync(Guid branch,Guid requestId,
        RestaurantModelCompareRequest trustedRequest,bool preferFree=false,CancellationToken ct=default)
        => CompareCoreAsync(branch,requestId,trustedRequest,preferFree,permitPaid:true,ct);

    private async Task<SyntheticSuggestionResult> CompareCoreAsync(Guid branch,Guid requestId,
        RestaurantModelCompareRequest trustedRequest,bool preferFree,bool permitPaid,CancellationToken ct)
    {
        SyntheticModelBudget.RequireFixture(v3);
        static SyntheticSuggestionResult End(SyntheticSuggestionState x)=>new(x,[]);
        if(branch==Guid.Empty || requestId==Guid.Empty || trustedRequest.CityId==Guid.Empty ||
           !await core.Branches.AnyAsync(b=>b.Id==branch && b.CityId==trustedRequest.CityId,ct))
            return End(SyntheticSuggestionState.Invalid);

        var guard=new RestaurantModelSuggestionGuard(core,clock);
        return await RunAsync(branch,requestId,RestaurantModelPurpose.Discovery,preferFree,permitPaid,async (choice,token)=>{
            var resolved=await guard.ResolveAsync(trustedRequest,choice,token);
            return (resolved.Status switch
            {
                ModelSuggestionStatus.Compared=>new SyntheticSuggestionResult(SyntheticSuggestionState.Compared,resolved.Offers),
                ModelSuggestionStatus.NoVerifiedOffer=>End(SyntheticSuggestionState.NoVerifiedOffer),
                _=>End(SyntheticSuggestionState.Handoff)
            },resolved.Status!=ModelSuggestionStatus.Rejected);
        },End,ct);
    }

    public async Task<SandboxSupportAdvice> TrySupportAsync(Guid branch,Guid requestId,SandboxSupportTopic topic,CancellationToken ct=default)
    {
        SyntheticModelBudget.RequireFixture(v3);
        if(branch==Guid.Empty || requestId==Guid.Empty || !Enum.IsDefined(topic) ||
           !await core.Branches.AsNoTracking().AnyAsync(b=>b.Id==branch,ct))
            return SandboxSupportGuide.End(SyntheticSuggestionState.Invalid);
        return await RunAsync(branch,requestId,RestaurantModelPurpose.Support,preferFree:true,permitPaid:false,
            (choice,_)=>Task.FromResult(SandboxSupportGuide.Resolve(topic,choice)),SandboxSupportGuide.End,ct);
    }

    public async Task<SandboxOwnerDraft> TryOwnerDraftAsync(OrganizationSessionPrincipal? owner,Guid branch,
        Guid requestId,RestaurantDraftKind kind,CancellationToken ct=default)
    {
        SyntheticModelBudget.RequireFixture(v3);
        static SandboxOwnerDraft End(SyntheticSuggestionState state)=>new(state,null);
        var review=new RestaurantModelDraftReview(core,clock);
        if (requestId==Guid.Empty || !Enum.IsDefined(kind) || !await review.IsScopedOwner(owner,branch,ct))
            return End(SyntheticSuggestionState.Invalid);
        return await RunAsync(branch,requestId,RestaurantModelPurpose.OwnerDraft,preferFree:true,permitPaid:false,
            async (choice,token)=>{
                var result=await review.ReviewAsync(owner,branch,kind,choice,token);
                return result.State==RestaurantDraftReviewState.NeedsOwnerReview
                    ? (new SandboxOwnerDraft(SyntheticSuggestionState.Advised,result),true)
                    : (End(SyntheticSuggestionState.Handoff),false);
            },End,ct);
    }


    private async Task<T> RunAsync<T>(Guid branch,Guid requestId,RestaurantModelPurpose purposeCode,
        bool preferFree,bool permitPaid,Func<string?,CancellationToken,Task<(T Value,bool Valid)>> resolve,
        Func<SyntheticSuggestionState,T> end,CancellationToken ct) where T:class
    {
        var purpose=(byte)purposeCode;

        var candidates=await v3.Database.SqlQuery<SyntheticCandidate>($"""
            WITH Latest AS (
                SELECT Id,ProviderCode,ModelCode,MaxRialPerCall,Priority,DailyRialCap,SandboxOnly,SecretSlotId,
                    ROW_NUMBER() OVER(PARTITION BY ProviderCode ORDER BY Revision DESC) ordinal
                FROM v3.ModelProviderRevisions
                WHERE BranchId={branch} AND Purpose={purpose}
            )
            SELECT TOP(2) Id,ProviderCode,ModelCode,MaxRialPerCall,CONVERT(int,Priority) Priority
              FROM Latest WHERE ordinal=1 AND SandboxOnly=1 AND SecretSlotId IS NULL
                AND (ProviderCode<>'ollama' OR (DailyRialCap=0 AND MaxRialPerCall=0))
                AND ({permitPaid}=1 OR MaxRialPerCall=0)
              ORDER BY CASE WHEN {preferFree}=1 AND MaxRialPerCall=0 THEN 0 ELSE 1 END,Priority,ProviderCode,Id
            """).ToListAsync(ct);
        var meter=new SyntheticModelBudget(v3,clock,budget);
        for(byte n=0;n<candidates.Count;n++)
        {
            var c=candidates[n];
            const int plannedUnits=12;
            var reservation=await meter.ReserveAsync(branch,purpose,c.Id,requestId,(byte)(n+1),plannedUnits,c.MaxRialPerCall,ct);
            if(reservation.Decision!=SyntheticBudgetDecision.Reserved)
                return end(reservation.Decision switch {
                    SyntheticBudgetDecision.BudgetExceeded=>SyntheticSuggestionState.BudgetExceeded,
                    SyntheticBudgetDecision.Duplicate=>SyntheticSuggestionState.Duplicate,
                    _=>SyntheticSuggestionState.Invalid
                });

            var dispatch=await meter.ClaimDispatchAsync(branch,purpose,c.Id,requestId,reservation.ReservationId,ct);
            if(dispatch!=SyntheticBudgetDecision.DispatchClaimed)
                return end(dispatch==SyntheticBudgetDecision.Duplicate
                    ? SyntheticSuggestionState.Duplicate : SyntheticSuggestionState.Invalid);

            SandboxModelOutcome outcome=SandboxModelOutcome.Unavailable;byte? error=1;
            int? used=null;long? spent=null;T? result=null;
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                var response=await adapter.TryAsync(c,timeout.Token).WaitAsync(timeout.Token);
                if(response.Units is <0 or >plannedUnits || response.Rial<0 || response.Rial>c.MaxRialPerCall)
                { outcome=SandboxModelOutcome.InvalidOutput;error=3; }
                else
                {
                    used=response.Units;spent=response.Rial;
                    var checkedReply=await resolve(response.Choice,ct); result=checkedReply.Value;
                    if(!checkedReply.Valid){outcome=SandboxModelOutcome.InvalidOutput;error=2;}
                    else { outcome=SandboxModelOutcome.Succeeded;error=null; }
                }
            }
            catch(OperationCanceledException) when(!ct.IsCancellationRequested){}
            catch(TimeoutException){}
            finally
            {
                var recorded=await meter.SettleAsync(branch,reservation.ReservationId,used,spent,outcome,error,CancellationToken.None);
                if(recorded!=SyntheticBudgetDecision.Settled)
                    throw new InvalidOperationException("Synthetic outcome did not reconcile with its reservation.");
            }
            if(outcome==SandboxModelOutcome.Succeeded && result is not null)
                return result;
        }
        return end(SyntheticSuggestionState.Handoff);
    }
}
