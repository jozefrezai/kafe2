using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

internal enum OperationalDispatchState { NotAuthorized, NotDispatched, PendingAccounting, RejectedResponse, NeedsPurposeValidation }
internal sealed record OperationalDispatchResult(OperationalDispatchState State,RestaurantTextEnvelope? UntrustedResponse=null);

// Inputs are from the server resolver, not from a request DTO. No host registration or live connection is enabled.
internal sealed record OperationalDispatchSettings(ModelRouteVerification Verification,string Prompt,
    ModelVaultSlot? Slot=null,string? Envelope=null);

internal sealed class RestaurantOperationalDispatch(ModelOperationalBudgetLedger ledger,
    RestaurantModelCredentialVault vault,RestaurantModelProviderAdapter adapter)
{
    internal async Task<OperationalDispatchResult> DispatchCurrentAsync(RestaurantOperationalRouteStore routes,
        Guid branch,RestaurantModelPurpose purpose,Guid requestId,string input,int outputTokens,int totalUnits,
        bool preferNoProviderCharge,bool permitPaid,byte attempt=1,CancellationToken ct=default)
    {
        if(attempt is <1 or >2) return new(OperationalDispatchState.NotAuthorized);
        var eligible=await routes.ResolveAsync(branch,purpose,preferNoProviderCharge,permitPaid,ct);
        if(eligible.Count<attempt) return new(OperationalDispatchState.NotAuthorized);
        return await DispatchCoreAsync(eligible[attempt-1],requestId,input,outputTokens,totalUnits,attempt,true,ct);
    }

    // Existing sealed integration tests exercise the transport independently of the SQL route store.
    internal Task<OperationalDispatchResult> DispatchAsync(OperationalDispatchSettings settings,
        Guid requestId,string input,int outputTokens,int totalUnits,byte attempt=1,CancellationToken ct=default)=>
        DispatchCoreAsync(settings,requestId,input,outputTokens,totalUnits,attempt,false,ct);

    private async Task<OperationalDispatchResult> DispatchCoreAsync(OperationalDispatchSettings settings,
        Guid requestId,string input,int outputTokens,int totalUnits,byte attempt,bool requireCurrent,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var v=settings.Verification;
        var draft=v.Draft;
        var route=RestaurantModelRoutingCatalog.Plan(draft);
        if(!v.ConnectionVerified || route is null ||
            !RestaurantModelRequestRehearsal.ValidText(settings.Prompt,4096) ||
            !Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(settings.Prompt)))
                .Equals(v.ApprovedPromptSha256,StringComparison.OrdinalIgnoreCase) ||
            RestaurantModelRequestRehearsal.Build(route,draft.BranchId,draft.Purpose,draft.PromptRevisionId,
                settings.Prompt,input,outputTokens,totalUnits) is null)
            return new(OperationalDispatchState.NotAuthorized);

        ModelDispatchCredential? credential=null;
        if(draft.Provider!=RestaurantModelProvider.LocalOllama)
        {
            if(settings.Slot is not { } slot ||
                (credential=vault.Resolve(v,slot,settings.Envelope)) is null)
                return new(OperationalDispatchState.NotAuthorized);
        }
        else if(settings.Slot is not null || settings.Envelope is not null)
            return new(OperationalDispatchState.NotAuthorized);

        var reservation=await ledger.ReserveAsync(v,requestId,attempt,totalUnits,ct,requireCurrent);
        if(reservation.Hold is not { } hold ||
            RestaurantModelDispatchPermit.FromServerHold(v,hold) is not { } permit)
            return new(OperationalDispatchState.NotDispatched);

        var possibleClaim=false;
        var accounted=false;
        RestaurantTextEnvelope? response=null;
        try
        {
            response=await adapter.DispatchAsync(permit,route,requestId,settings.Prompt,input,outputTokens,credential,
                async (key,token)=>{
                    // A database error after commit leaves the claim uncertain. Keep its reserved amount.
                    possibleClaim=true;
                    possibleClaim=await ledger.ClaimAsync(key,token,requireCurrent?draft.Provider:null);
                    return possibleClaim;
                },TimeSpan.FromSeconds(2),ct);
        }
        finally
        {
            if(possibleClaim)
            {
                using var finish=new CancellationTokenSource(TimeSpan.FromSeconds(4));
                // No provider-reported amount is an authoritative invoice. Conserve the full monetary cap.
                var measured=response is {State:RestaurantTextEnvelopeState.Text,Units:>0} ? response.Units : null;
                try
                {
                    var settlement=await ledger.SettleAsync(hold,measured.HasValue?OperationalMeterOutcome.Measured:
                        OperationalMeterOutcome.UnknownCharge,measured,measured.HasValue?hold.MaximumRial:null,finish.Token);
                    accounted=settlement==OperationalBudgetDecision.Settled;
                }
                catch(Exception e) when(e is SqlException or DbUpdateException or TimeoutException or OperationCanceledException)
                {
                    // SQL retains the reserved ceiling; recovery is a separate internal operation.
                }
            }
        }
        if(!possibleClaim)return new(OperationalDispatchState.NotDispatched);
        if(!accounted)return new(OperationalDispatchState.PendingAccounting);
        return response?.State==RestaurantTextEnvelopeState.Text
            ?new(OperationalDispatchState.NeedsPurposeValidation,response)
            :new(OperationalDispatchState.RejectedResponse);
    }
}
