using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace Kafe2.Infrastructure.RestaurantWeb;

// Internal snapshots from the server's verification, budget and protected credential stores.
// They must not be constructed from API DTOs. The durable ledger owns cross-process idempotency.
internal sealed record ModelRouteVerification(Guid ProviderRevisionId, RestaurantModelRouteDraft Draft,
    bool ConnectionVerified, string ApprovedPromptSha256);
internal sealed record ModelBudgetHold(Guid Id, Guid RequestId, Guid ProviderRevisionId, Guid BranchId,
    RestaurantModelPurpose Purpose, int Units, long MaximumRial, DateTimeOffset ReservedAt);
internal sealed class ModelDispatchCredential(Guid slot, Guid branch, RestaurantModelPurpose purpose,
    RestaurantModelProvider provider, Guid revision, string value)
{
    internal bool TryBind(RestaurantModelRouteDraft draft, Guid expectedRevision, HttpRequestMessage request)
    {
        if(expectedRevision!=revision || draft.ProtectedSecretSlotId!=slot || draft.BranchId!=branch || draft.Purpose!=purpose ||
            draft.Provider!=provider || value is not {Length:>=1 and <=2048} ||
            value.Any(c=>!(char.IsAsciiLetterOrDigit(c)||c is '-' or '_' or '.' or '~' or '+' or '/' or '=')))
            return false;
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",value);
        return true;
    }
}

/// <summary>One preparation per verified server hold within this process. Not wired to a live provider.</summary>
internal sealed class RestaurantModelDispatchPermit
{
    private readonly ModelRouteVerification verification;
    private readonly ModelBudgetHold hold;
    private int consumed;
    internal ModelBudgetHold Hold=>hold;
    internal bool IsCurrent(DateTimeOffset now)=>now>=hold.ReservedAt && now-hold.ReservedAt<=TimeSpan.FromSeconds(30);

    private RestaurantModelDispatchPermit(ModelRouteVerification verification,ModelBudgetHold hold)
    {
        this.verification=verification;
        this.hold=hold;
    }

    internal static RestaurantModelDispatchPermit? FromServerHold(ModelRouteVerification verification,ModelBudgetHold hold)
    {
        var draft=verification.Draft;
        if(!verification.ConnectionVerified || verification.ProviderRevisionId==Guid.Empty ||
            RestaurantModelRoutingCatalog.Plan(draft) is null ||
            hold.Id==Guid.Empty || hold.RequestId==Guid.Empty || hold.ProviderRevisionId!=verification.ProviderRevisionId ||
            hold.BranchId!=draft.BranchId || hold.Purpose!=draft.Purpose || hold.Units is <2 or >65536 ||
            hold.Units>draft.DailyUnits || hold.MaximumRial!=draft.PerCallRial ||
            verification.ApprovedPromptSha256 is not {Length:64} ||
            !verification.ApprovedPromptSha256.All(char.IsAsciiHexDigit))
            return null;
        return new(verification,hold);
    }

    internal HttpRequestMessage? Prepare(RestaurantModelRoutePlan route,Guid requestId,string approvedPrompt,
        string input,int outputTokens,DateTimeOffset now,ModelDispatchCredential? credential)
    {
        var age=now-hold.ReservedAt;
        if(requestId!=hold.RequestId || verification.Draft!=route.Draft ||
            age<TimeSpan.Zero || age>TimeSpan.FromSeconds(30) ||
            !RestaurantModelRequestRehearsal.ValidText(approvedPrompt,4096) ||
            !Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(approvedPrompt)))
                .Equals(verification.ApprovedPromptSha256,StringComparison.OrdinalIgnoreCase))
            return null;
        var body=RestaurantModelRequestRehearsal.Build(route,hold.BranchId,hold.Purpose,route.Draft.PromptRevisionId,
            approvedPrompt,input,outputTokens,hold.Units);
        if(body is null) return null;
        var message=new HttpRequestMessage(HttpMethod.Post,route.Address)
        {
            Content=new StringContent(body,Encoding.UTF8,"application/json")
        };
        var local=route.Draft.Provider==RestaurantModelProvider.LocalOllama;
        if((local ? credential is not null : credential is null || !credential.TryBind(route.Draft,verification.ProviderRevisionId,message)) ||
            Interlocked.CompareExchange(ref consumed,1,0)!=0)
        {
            message.Dispose();
            return null;
        }
        return message;
    }
}

