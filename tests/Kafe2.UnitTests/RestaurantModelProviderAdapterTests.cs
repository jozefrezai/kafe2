using System.Net;
using System.Security.Cryptography;
using System.Text;
using Kafe2.Infrastructure.RestaurantWeb;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class RestaurantModelProviderAdapterTests
{
    [Fact]
    public async Task ValidRequestRequiresAnAtomicClaimBeforeAnyWireCall()
    {
        const string prompt="Approved";
        var now=TimeProvider.System.GetUtcNow();
        var draft=new RestaurantModelRouteDraft(Guid.NewGuid(),RestaurantModelPurpose.Support,RestaurantModelProvider.LocalOllama,
            "fixture-model",Guid.NewGuid(),null,null,1,100,0,0,0);
        var revision=Guid.NewGuid();
        var hold=new ModelBudgetHold(Guid.NewGuid(),Guid.NewGuid(),revision,draft.BranchId,draft.Purpose,20,0,now);
        var verification=new ModelRouteVerification(revision,draft,true,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(prompt))));
        var route=RestaurantModelRoutingCatalog.Plan(draft)!;
        var wire=new RecordingHandler();
        using var adapter=new RestaurantModelProviderAdapter(wire,TimeProvider.System);
        var claims=0;
        Task<RestaurantTextEnvelope> Send(string body,bool allow)=>adapter.DispatchAsync(
            RestaurantModelDispatchPermit.FromServerHold(verification,hold)!,route,hold.RequestId,prompt,body,
            4,null,(h,_)=>{
                Assert.Equal(hold,h);
                Assert.Equal(0,wire.Calls);
                claims++;
                return Task.FromResult(allow);
            },TimeSpan.FromSeconds(1));
        Assert.Equal(RestaurantTextEnvelopeState.Invalid,(await Send("",true)).State);
        Assert.Equal(0,claims);
        Assert.Equal(RestaurantTextEnvelopeState.Invalid,(await Send("hello",false)).State);
        Assert.Equal(1,claims);
        Assert.Equal(0,wire.Calls);
        Assert.Equal(RestaurantTextEnvelopeState.ProviderUnavailable,(await Send("hello",true)).State);
        Assert.Equal(2,claims);
        Assert.Equal(1,wire.Calls);
    }

    private sealed class RecordingHandler:HttpMessageHandler
    {
        internal int Calls {get;private set;}
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Calls++;
            Assert.True(request.RequestUri!.IsLoopback);
            Assert.Null(request.Headers.Authorization);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }
    }
}
