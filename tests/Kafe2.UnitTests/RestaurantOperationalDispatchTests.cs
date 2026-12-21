using System.Net;
using System.Security.Cryptography;
using System.Text;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class RestaurantOperationalDispatchTests
{
    [OperationalModelLedgerFact]
    public async Task VerifiedSecretBudgetAndDurableClaimPrecedeWireAndUnknownCannotRetry()
    {
        var name=Environment.GetEnvironmentVariable("KAFE2_OPERATIONAL_LEDGER_DB");
        Assert.Equal(name,Environment.GetEnvironmentVariable("KAFE2_V3_WEB_LOCALDB"));
        Assert.Matches(@"\AKafe2_Demo_[a-f0-9]{12}\z",name!);
        var factory=new KafeRestaurantWebDesignFactory();
        await using var db=factory.CreateDbContext([]);
        var b=(await db.Database.SqlQueryRaw<Guid>("SELECT TOP(1) Id AS [Value] FROM dbo.Branches WHERE BusinessReview=1 AND OwnerAcceptance=1 ORDER BY Id").ToArrayAsync()).Single();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT v3.ModelOperationalBudgetPolicies(Id,BranchId,Purpose,Revision,Enabled,DailyRial,MonthlyRial,DailyUnits,MonthlyUnits)
            VALUES(NEWID(),{b},3,1,1,60,60,1000,1000);
            """);
        const string prompt="approved local fixture";
        var slot=new ModelVaultSlot(Guid.NewGuid(),Guid.NewGuid(),1,null);
        var draft=new RestaurantModelRouteDraft(b,RestaurantModelPurpose.OwnerDraft,RestaurantModelProvider.OpenAi,
            "fixture-model",Guid.NewGuid(),slot.Id,null,0,1000,60,60,30);
        var v=new ModelRouteVerification(Guid.NewGuid(),draft,true,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(prompt))));
        var vault=new RestaurantModelCredentialVault(new EphemeralDataProtectionProvider());
        var settings=new OperationalDispatchSettings(v,prompt,slot,vault.Seal(v,slot,"fixture-only-token"u8));
        var requestOne=Guid.NewGuid();
        var requestTwo=Guid.NewGuid();
        var headersSeen=0;
        var wire=new LocalHandler(async request=>{
            Assert.Equal("https://api.openai.com/v1/chat/completions",request.RequestUri!.AbsoluteUri);
            Assert.Equal("fixture-only-token",request.Headers.Authorization?.Parameter);
            await using var witness=factory.CreateDbContext([]);
            var active=(await witness.Database.SqlQuery<int>($"""
                SELECT COUNT(*) AS [Value] FROM v3.ModelOperationalBudgetLeases
                WHERE BranchId={b} AND Purpose=3 AND ClaimedUtc IS NOT NULL AND CompletedUtc IS NULL
                """).ToListAsync()).Single();
            Assert.Equal(1,active);
            if(++headersSeen==1)return new(HttpStatusCode.ServiceUnavailable);
            return new(HttpStatusCode.OK){
                Content=new StringContent("""{"choices":[{"index":0,"message":{"role":"assistant","content":"fixture untrusted text"},"finish_reason":"stop"}],"usage":{"prompt_tokens":3,"completion_tokens":2,"total_tokens":5}}""",
                    Encoding.UTF8,"application/json")
            };
        });
        using var adapter=new RestaurantModelProviderAdapter(wire,TimeProvider.System);
        var coordinator=new RestaurantOperationalDispatch(new ModelOperationalBudgetLedger(db,TimeProvider.System),vault,adapter);
        foreach(var bad in new[]{settings with{Prompt="altered"},settings with{Envelope="invalid"},
            settings with{Slot=slot with{RetiredUtc=DateTimeOffset.UtcNow}},settings with{Verification=v with{ConnectionVerified=false}}})
            Assert.Equal(OperationalDispatchState.NotAuthorized,(await coordinator.DispatchAsync(bad,requestOne,"local fixture",6,40)).State);
        Assert.Equal(0,headersSeen);
        Assert.Equal(OperationalDispatchState.RejectedResponse,(await coordinator.DispatchAsync(settings,requestOne,"local fixture",6,40)).State);
        Assert.Equal(OperationalDispatchState.NotDispatched,(await coordinator.DispatchAsync(settings,requestOne,"local fixture",6,40)).State);
        Assert.Equal(OperationalDispatchState.NotDispatched,(await coordinator.DispatchAsync(settings,requestOne,"local fixture",6,40,2)).State);
        var good=await coordinator.DispatchAsync(settings,requestTwo,"local fixture",6,40);
        Assert.Equal(OperationalDispatchState.NeedsPurposeValidation,good.State);
        Assert.Equal("fixture untrusted text",good.UntrustedResponse?.UntrustedText);
        Assert.Equal(OperationalDispatchState.NotDispatched,(await coordinator.DispatchAsync(settings,Guid.NewGuid(),"local fixture",6,40)).State);
        Assert.Equal(2,headersSeen);
        var total=(await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM v3.ModelOperationalBudgetLeases WHERE BranchId={b} AND Purpose=3
            AND SpentRial=30 AND ((RequestId={requestOne} AND Outcome=2 AND UsedUnits=40)
                OR (RequestId={requestTwo} AND Outcome=1 AND UsedUnits=5))
            """).ToListAsync()).Single();
        Assert.Equal(2,total);
    }

    private sealed class LocalHandler(Func<HttpRequestMessage,Task<HttpResponseMessage>> send):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)=>send(request);
    }
}
