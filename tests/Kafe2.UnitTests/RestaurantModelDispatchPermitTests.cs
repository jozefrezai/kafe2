using System.Security.Cryptography;
using System.Text;
using Kafe2.Infrastructure.RestaurantWeb;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class RestaurantModelDispatchPermitTests
{
    private const string Prompt="Approved fixture prompt";
    private const string Input="Fixture only";
    private const string Token="fixture-only-not-a-real-secret";
    private static readonly DateTimeOffset Now=new(2026,1,1,0,0,0,TimeSpan.Zero);

    private static (ModelRouteVerification Verified, ModelBudgetHold Hold, RestaurantModelRoutePlan Route)
        Fixture(RestaurantModelProvider provider=RestaurantModelProvider.OpenAi)
    {
        var local=provider==RestaurantModelProvider.LocalOllama;
        var draft=new RestaurantModelRouteDraft(Guid.NewGuid(),RestaurantModelPurpose.Support,provider,
            "fixture-model",Guid.NewGuid(),local?null:Guid.NewGuid(),null,1,100,local?0:80,local?0:200,local?0:40);
        var revision=Guid.NewGuid();
        var verify=new ModelRouteVerification(revision,draft,true,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Prompt))));
        return (verify,new(Guid.NewGuid(),Guid.NewGuid(),revision,draft.BranchId,draft.Purpose,20,
            local?0:40,Now),RestaurantModelRoutingCatalog.Plan(draft)!);
    }

    private static ModelDispatchCredential Key(RestaurantModelRouteDraft draft,Guid revision,string token=Token)=>
        new(draft.ProtectedSecretSlotId!.Value,draft.BranchId,draft.Purpose,draft.Provider,revision,token);

    [Fact]
    public void RefusesUnverifiedRoutesAndWrongBudgetScope()
    {
        var (verified,hold,_)=Fixture();
        Assert.Null(RestaurantModelDispatchPermit.FromServerHold(verified with {ConnectionVerified=false},hold));
        Assert.Null(RestaurantModelDispatchPermit.FromServerHold(verified,hold with {BranchId=Guid.NewGuid()}));
        Assert.Null(RestaurantModelDispatchPermit.FromServerHold(verified,hold with {Purpose=RestaurantModelPurpose.Discovery}));
        Assert.Null(RestaurantModelDispatchPermit.FromServerHold(verified,hold with {ProviderRevisionId=Guid.NewGuid()}));
        Assert.Null(RestaurantModelDispatchPermit.FromServerHold(verified,hold with {MaximumRial=39}));
        Assert.Null(RestaurantModelDispatchPermit.FromServerHold(verified,hold with {Units=101}));
    }

    [Fact]
    public async Task KeyIsBoundToOneDestinationAndOnlyInTheAuthorizationHeader()
    {
        var (verified,hold,route)=Fixture();
        var grant=RestaurantModelDispatchPermit.FromServerHold(verified,hold)!;
        Assert.Null(grant.Prepare(route with {Address=new Uri("https://example.test/")},hold.RequestId,Prompt,Input,4,Now,Key(route.Draft,verified.ProviderRevisionId)));
        Assert.Null(grant.Prepare(route,hold.RequestId,Prompt,Input,4,Now,Key(route.Draft with {ProtectedSecretSlotId=Guid.NewGuid()},verified.ProviderRevisionId)));
        Assert.Null(grant.Prepare(route,hold.RequestId,Prompt,Input,4,Now,Key(route.Draft,verified.ProviderRevisionId,"bad\r\nheader")));
        Assert.Null(grant.Prepare(route,hold.RequestId,Prompt,Input,4,Now,Key(route.Draft,Guid.NewGuid())));
        using var request=grant.Prepare(route,hold.RequestId,Prompt,Input,4,Now,Key(route.Draft,verified.ProviderRevisionId));
        Assert.NotNull(request);
        Assert.Equal(route.Address,request.RequestUri);
        Assert.Equal("Bearer",request.Headers.Authorization?.Scheme);
        Assert.Equal(Token,request.Headers.Authorization?.Parameter);
        Assert.DoesNotContain(Token,request.RequestUri!.AbsoluteUri);
        Assert.DoesNotContain(Token,await request.Content!.ReadAsStringAsync());
    }

    [Fact]
    public async Task MatchingPermitAllowsOnlyOneConcurrentPreparation()
    {
        var (verified,hold,route)=Fixture();
        var grant=RestaurantModelDispatchPermit.FromServerHold(verified,hold)!;
        Assert.Null(grant.Prepare(route,Guid.NewGuid(),Prompt,Input,4,Now,Key(route.Draft,verified.ProviderRevisionId)));
        Assert.Null(grant.Prepare(route,hold.RequestId,Prompt+" changed",Input,4,Now,Key(route.Draft,verified.ProviderRevisionId)));
        Assert.Null(grant.Prepare(route,hold.RequestId,Prompt,Input,4,Now.AddSeconds(31),Key(route.Draft,verified.ProviderRevisionId)));
        Assert.Null(grant.Prepare(route,hold.RequestId,Prompt,Input,20,Now,Key(route.Draft,verified.ProviderRevisionId)));
        var outcomes=await Task.WhenAll(Enumerable.Range(0,8).Select(_=>Task.Run(
            ()=>grant.Prepare(route,hold.RequestId,Prompt,Input,4,Now,Key(route.Draft,verified.ProviderRevisionId)))));
        try { Assert.Single(outcomes.OfType<HttpRequestMessage>()); }
        finally { foreach(var m in outcomes) m?.Dispose(); }
    }

    [Fact]
    public void LoopbackNeverReceivesARemoteCredential()
    {
        var (verified,hold,route)=Fixture(RestaurantModelProvider.LocalOllama);
        var grant=RestaurantModelDispatchPermit.FromServerHold(verified,hold)!;
        var (_,_,external)=Fixture();
        Assert.Null(grant.Prepare(route,hold.RequestId,Prompt,Input,4,Now,Key(external.Draft,verified.ProviderRevisionId)));
        using var request=grant.Prepare(route,hold.RequestId,Prompt,Input,4,Now,null);
        Assert.NotNull(request);
        Assert.True(request.RequestUri!.IsLoopback);
        Assert.Null(request.Headers.Authorization);
    }
}

