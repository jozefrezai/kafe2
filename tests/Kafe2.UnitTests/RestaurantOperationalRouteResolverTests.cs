using System.Security.Cryptography;
using System.Text;
using Kafe2.Infrastructure.RestaurantWeb;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class RestaurantOperationalRouteResolverTests
{
    private static readonly Guid Branch=Guid.NewGuid();
    private static readonly DateTimeOffset Now=new(2026,12,16,11,0,0,TimeSpan.Zero);
    private static string Digest(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static OperationalRouteRevision Route(RestaurantModelProvider provider=RestaurantModelProvider.OpenAi,long rial=1,byte priority=1)
    {
        var slot=new ModelVaultSlot(Guid.NewGuid(),Guid.NewGuid(),RestaurantModelCredentialVault.ProtectedEnvelopeKind,null);
        var draft=new RestaurantModelRouteDraft(Branch,RestaurantModelPurpose.Support,provider,"fixture",
            Guid.NewGuid(),slot.Id,null,priority,50,5,20,rial);
        return new(Guid.NewGuid(),draft,OperationalRouteState.Enabled,"prompt",slot,"sealed-envelope");
    }
    private static OperationalConnectionReceipt Verify(OperationalRouteRevision row)=>
        new(row.Id,row.Draft,Digest(row.Prompt),row.Slot!.Value,Digest(row.Envelope!),Now.AddMinutes(-1),Now.AddMinutes(1));

    [Fact]
    public void DefaultDeniesUnverifiedRetiredRevokedAndExpiredRoutes()
    {
        var r=Route();var v=Verify(r);
        void Denied(OperationalRouteRevision row,params OperationalConnectionReceipt[] receipts)=>
            Assert.Empty(RestaurantOperationalRouteResolver.Resolve(Branch,r.Draft.Purpose,[row],receipts,Now,true,true));
        Denied(r);
        Denied(r with{State=OperationalRouteState.PendingVerification},v);
        Denied(r with{State=OperationalRouteState.Disabled},v);
        Denied(r with{State=OperationalRouteState.Retired},v);
        Denied(r with{Slot=r.Slot!.Value with{RetiredUtc=Now}},v);
        Denied(r,v with{Revoked=true});
        Denied(r,v with{ValidUntilUtc=Now});
        Denied(r,v with{ConfirmedUtc=Now.AddSeconds(1)});
        Denied(r,v,v);
    }

    [Fact]
    public void RejectsChangedPromptCredentialRevisionAndScope()
    {
        var r=Route();var v=Verify(r);
        foreach(var changed in new[]{r with{Prompt="new prompt"},r with{Envelope="rotated"},
            r with{Id=Guid.NewGuid()},r with{Draft=r.Draft with{Model="changed"}},
            r with{Draft=r.Draft with{Purpose=RestaurantModelPurpose.Discovery}},
            r with{Draft=r.Draft with{BranchId=Guid.NewGuid()}},
            r with{Slot=r.Slot!.Value with{LocatorId=Guid.NewGuid()}}})
            Assert.Empty(RestaurantOperationalRouteResolver.Resolve(Branch,r.Draft.Purpose,[changed],[v],Now,true,true));
        Assert.Empty(RestaurantOperationalRouteResolver.Resolve(Branch,r.Draft.Purpose,[r,r with{Id=Guid.NewGuid()}],[v],Now,true,true));
    }

    [Fact]
    public void SelectsVerifiedRoutesAccordingToPolicyAndReturnsAtMostTwo()
    {
        var a=Route();var b=Route(RestaurantModelProvider.Nvidia,0,5);var c=Route(RestaurantModelProvider.Gemini,0,2);
        var rows=new[]{a,b,c};var checks=rows.Select(Verify).ToArray();
        Guid[] Ids(bool freeFirst,bool paid)=>RestaurantOperationalRouteResolver.Resolve(Branch,a.Draft.Purpose,rows,checks,Now,
            freeFirst,paid).Select(x=>x.Verification.ProviderRevisionId).ToArray();
        Assert.Equal(new[]{c.Id,b.Id},Ids(true,true));
        Assert.Equal(new[]{c.Id,b.Id},Ids(false,false));
        Assert.Equal(new[]{a.Id,c.Id},Ids(false,true));
        Assert.All(rows,x=>Assert.False(RestaurantModelRoutingCatalog.Plan(x.Draft)!.CanSendLive));
    }
}
