using System.Net;
using System.Security.Cryptography;
using System.Text;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class OperationalModelIntegratedAcceptanceTests
{
    private static string Digest(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    [OperationalModelLedgerFact]
    public async Task CurrentSqlSettingsVaultAndBudgetReachOnlySealedTransport()
    {
        var name=Environment.GetEnvironmentVariable("KAFE2_OPERATIONAL_LEDGER_DB");
        Assert.Equal(name,Environment.GetEnvironmentVariable("KAFE2_V3_WEB_LOCALDB"));
        Assert.Matches(@"\AKafe2_Demo_[a-f0-9]{12}\z",name!);
        var factory=new KafeRestaurantWebDesignFactory();
        await using var db=factory.CreateDbContext([]);
        var b=(await db.Database.SqlQueryRaw<Guid>(
            "SELECT TOP(1) Id AS [Value] FROM dbo.Branches WHERE BusinessReview=1 AND OwnerAcceptance=1 ORDER BY Id DESC").ToArrayAsync()).Single();
        var clock=new AdjustableClock(DateTimeOffset.UtcNow);
        const RestaurantModelPurpose purpose=RestaurantModelPurpose.Discovery;
        var vault=new RestaurantModelCredentialVault(new EphemeralDataProtectionProvider());
        var slot=new ModelVaultSlot(Guid.NewGuid(),Guid.NewGuid(),1,null);
        var draft=new RestaurantModelRouteDraft(b,purpose,RestaurantModelProvider.OpenAi,"fixture-model",
            Guid.NewGuid(),slot.Id,null,0,1000,30,30,5);
        const string prompt="approved synthetic text";
        var check=new ModelRouteVerification(Guid.NewGuid(),draft,true,Digest(prompt));
        var envelope=vault.Seal(check,slot,"fixture-scope-only"u8)!;
        var now=clock.GetUtcNow();
        var expires=now.AddMinutes(2);
        var envelopeHash=Digest(envelope);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT v3.ModelOperationalBudgetPolicies(Id,BranchId,Purpose,Revision,Enabled,DailyRial,MonthlyRial,DailyUnits,MonthlyUnits)
            VALUES(NEWID(),{b},1,1,1,30,30,1000,1000);
            """);
        var wire=new RecordingHandler();
        using var adapter=new RestaurantModelProviderAdapter(wire,clock);
        var ledger=new ModelOperationalBudgetLedger(db,clock);
        var runner=new RestaurantOperationalDispatch(ledger,vault,adapter);
        var store=new RestaurantOperationalRouteStore(db,clock);
        async Task<OperationalDispatchResult> Run(Guid branch,bool paid=true,Guid? id=null)=>
            await runner.DispatchCurrentAsync(store,branch,purpose,id??Guid.NewGuid(),"synthetic question",6,40,true,paid);
        Assert.Equal(OperationalDispatchState.NotAuthorized,(await Run(b)).State);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT v3.OperationalModelRoutes(Id,BranchId,Purpose,Provider,Revision,State,Model,PromptRevisionId,
                Prompt,Priority,DailyUnits,DailyRial,MonthlyRial,PerCallRial,SlotId,LocatorId,
                Envelope,VerifiedUtc,ValidUntilUtc,PromptSha256,EnvelopeSha256)
            VALUES({check.ProviderRevisionId},{b},1,1,1,2,{draft.Model},{draft.PromptRevisionId},{prompt},
                0,1000,30,30,5,{slot.Id},{slot.LocatorId},{envelope},{now},{expires},{check.ApprovedPromptSha256},{envelopeHash});
            """);
        Assert.Equal(OperationalDispatchState.NotAuthorized,(await Run(Guid.NewGuid())).State);
        Assert.Equal(OperationalDispatchState.NotAuthorized,(await Run(b,paid:false)).State);
        Assert.Equal(0,wire.Calls);
        var request=Guid.NewGuid();
        Assert.Equal(OperationalDispatchState.NeedsPurposeValidation,(await Run(b,id:request)).State);
        Assert.Equal(OperationalDispatchState.NotDispatched,(await Run(b,id:request)).State);
        Assert.Equal(1,wire.Calls);

        var fallbackKey=Guid.NewGuid();
        var expired=(await ledger.ReserveAsync(check,fallbackKey,1,40)).Hold!;
        clock.Now=clock.Now.AddSeconds(31);
        Assert.Equal(OperationalBudgetDecision.Settled,
            await ledger.SettleAsync(expired,OperationalMeterOutcome.ExpiredUnsent,null,null));
        var sameProvider=(await ledger.ReserveAsync(check,fallbackKey,2,40,
            requireDifferentPreviousProvider:true)).Decision;
        Assert.Equal(OperationalBudgetDecision.Invalid,sameProvider);
        var alternate=check with{ProviderRevisionId=Guid.NewGuid(),Draft=draft with{Provider=RestaurantModelProvider.Gemini}};
        Assert.Equal(OperationalBudgetDecision.Reserved,(await ledger.ReserveAsync(alternate,fallbackKey,2,40,
            requireDifferentPreviousProvider:true)).Decision);
        var hold=(await ledger.ReserveAsync(check,Guid.NewGuid(),1,40)).Hold!;
        Assert.NotNull(hold);
        await using(var changed=factory.CreateDbContext([]))
            await changed.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT v3.OperationalModelRoutes(Id,BranchId,Purpose,Provider,Revision,State,Model,PromptRevisionId,
                    Prompt,Priority,DailyUnits,DailyRial,MonthlyRial,PerCallRial,SlotId,LocatorId)
                VALUES(NEWID(),{b},1,1,2,3,{draft.Model},{draft.PromptRevisionId},{prompt},
                    0,1000,30,30,5,{slot.Id},{slot.LocatorId});
                """);
        Assert.False(await ledger.ClaimAsync(hold,requireCurrentProvider:RestaurantModelProvider.OpenAi));
        Assert.Equal(OperationalDispatchState.NotAuthorized,(await Run(b)).State);
        Assert.Equal(1,wire.Calls);
    }

    private sealed class AdjustableClock(DateTimeOffset now):TimeProvider
    {
        public DateTimeOffset Now {get;set;}=now;
        public override DateTimeOffset GetUtcNow()=>Now;
    }

    private sealed class RecordingHandler:HttpMessageHandler
    {
        public int Calls {get;private set;}
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Assert.Equal("https://api.openai.com/v1/chat/completions",request.RequestUri!.AbsoluteUri);
            Assert.Equal("fixture-scope-only",request.Headers.Authorization?.Parameter);
            Calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){
                Content=new StringContent("""{"choices":[{"index":0,"message":{"role":"assistant","content":"synthetic answer"},"finish_reason":"stop"}],"usage":{"total_tokens":5}}""",
                    Encoding.UTF8,"application/json")
            });
        }
    }
}
