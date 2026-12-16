using System.Text.Json;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.EntityFrameworkCore;

internal static class ModelDraftReviewProbe
{
    internal static async Task Run(KafeRestaurantWebDbContext v3,KafeDbContext core,TimeProvider clock,Guid branch,Guid owner,Guid other,Guid otherBranch,Guid approvedOffer)
    {
        var category=await core.Set<MenuCategory>().AsNoTracking().Where(x=>x.BranchId==branch).Select(x=>x.Id).FirstOrDefaultAsync();
        if(category==Guid.Empty)
        {
            category=Guid.NewGuid();
            core.Add(new MenuCategory{Id=category,BranchId=branch,Name="Synthetic menu"});
        }
        var item=Guid.NewGuid();var variant=Guid.NewGuid();
        core.Add(new MenuItem{Id=item,BranchId=branch,CategoryId=category,Name="Synthetic meal",IsActive=true,PreparationMinutes=12,Kind=(MenuItemKind)1});
        core.Add(new MenuVariant{Id=variant,BranchId=branch,ItemId=item,SizeName="Single",StockOnHand=2});
        core.Add(new MenuVariantPrice{Id=Guid.NewGuid(),VariantId=variant,PriceRial=1_270_000,EffectiveFromUtc=clock.GetUtcNow().AddDays(-1)});
        await core.SaveChangesAsync();

        var service=new RestaurantModelDraftReview(core,clock);
        var now=clock.GetUtcNow();var signed=new OrganizationSessionPrincipal(owner,now.AddMinutes(10));
        var foreign=new OrganizationSessionPrincipal(other,now.AddMinutes(10));
        var menu=JsonSerializer.Serialize(new{draft="menu",reference=variant});
        var advertisement=JsonSerializer.Serialize(new{draft="advertisement",reference=approvedOffer});
        var offersBefore=await core.Set<BranchOffer>().CountAsync();
        var purchasesBefore=await core.Set<Purchase>().CountAsync();
        var m=await service.ReviewAsync(signed,branch,RestaurantDraftKind.Menu,menu);
        Check(m is {State: RestaurantDraftReviewState.NeedsOwnerReview, VerifiedPriceRial:1_270_000,CanPublish:false},
            "menu draft uses a signed branch owner and current verified server price; it cannot publish");
        Check((await service.ReviewAsync(foreign,branch,RestaurantDraftKind.Menu,menu)).State==RestaurantDraftReviewState.Forbidden&&
            (await service.ReviewAsync(signed,otherBranch,RestaurantDraftKind.Menu,menu)).State==RestaurantDraftReviewState.Forbidden&&
            (await service.ReviewAsync(signed,branch,RestaurantDraftKind.Menu,
                JsonSerializer.Serialize(new{draft="menu",reference=variant,price=1,action="publish"}))).State==RestaurantDraftReviewState.Rejected,
            "model draft rejects out-of-scope owners and extra price or publish commands");
        var approved=await core.Set<BranchOffer>().AsNoTracking().SingleAsync(x=>x.Id==approvedOffer);
        var a=await service.ReviewAsync(signed,branch,RestaurantDraftKind.Advertisement,advertisement);
        Check(a.State==RestaurantDraftReviewState.NeedsOwnerReview&&a.VerifiedDiscountBasisPoints==approved.DiscountBasisPoints&&!a.CanPublish &&
              await core.Set<BranchOffer>().CountAsync()==offersBefore&&await core.Set<Purchase>().CountAsync()==purchasesBefore,
            "advertisement draft uses only the approved offer discount and creates no offer, purchase or publication");
        var signal=await service.ReviewPaymentSignalsAsync(signed,branch);
        Check(signal is {CanBlockAccount:false}&&await service.ReviewPaymentSignalsAsync(foreign,branch)==null,
            "unresolved gateway signals stay aggregated for a scoped owner and cannot block accounts");


        // Future relative to other fixture activity; only the rows inserted here enter this 24-hour review window.
        var signalsNow=now.AddDays(10);
        var signalsClock=new FakeClock(signalsNow);
        var signedForSignals=new OrganizationSessionPrincipal(owner,signalsNow.AddMinutes(2));
        await using(var auditDb=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>()
            .UseSqlServer(core.Database.GetConnectionString()!).Options))
        await using(var auditTx=await auditDb.Database.BeginTransactionAsync())
        {
            var review=new RestaurantModelDraftReview(auditDb,signalsClock);
            var ids=await (from payment in auditDb.Set<PurchasePayment>().AsNoTracking()
                join order in auditDb.Set<Purchase>().AsNoTracking() on payment.PurchaseId equals order.Id
                where order.BranchId==branch orderby payment.Id select payment.Id).Take(3).ToArrayAsync();
            Check(ids.Length==3 && (await review.ReviewPaymentSignalsAsync(signedForSignals,branch))
                is {AttemptCount:0,UnresolvedCount:0,PaymentsWithRepeatedDeclines:0,NeedsManualReview:false},
                "payment signal reviewer reports zero for an empty authorized time window");
            await auditDb.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.PurchasePayments SET State={(int)PaymentState.Uncertain} WHERE Id={ids[0]};
                UPDATE dbo.PurchasePayments SET State={(int)PaymentState.Declined} WHERE Id={ids[1]};
                UPDATE dbo.PurchasePayments SET State={(int)PaymentState.Received} WHERE Id={ids[2]};
                """);
            var rows=new[]{
                (ids[0],PaymentState.Uncertain,signalsNow.AddHours(-24)),
                (ids[0],PaymentState.Verifying,signalsNow.AddMinutes(-20)),
                (ids[1],PaymentState.Declined,signalsNow.AddMinutes(-10)),
                (ids[1],PaymentState.Declined,signalsNow.AddMinutes(-5)),
                (ids[1],PaymentState.Declined,signalsNow),
                (ids[2],PaymentState.Declined,signalsNow.AddMinutes(-40)),
                (ids[2],PaymentState.Declined,signalsNow.AddMinutes(-30)),
                (ids[2],PaymentState.Declined,signalsNow.AddMinutes(-20)),
                (ids[2],PaymentState.Received,signalsNow.AddMinutes(-15)),
                (ids[0],PaymentState.Uncertain,signalsNow.AddHours(-24).AddSeconds(-1)),
                (ids[0],PaymentState.Uncertain,signalsNow.AddSeconds(1))
            };
            foreach(var (id,state,stamp) in rows)
                auditDb.Add(new GatewayAttempt{Id=Guid.NewGuid(),PaymentId=id,ProviderCode="synthetic-review",State=state,
                    StartedUtc=stamp,RequestReference=Guid.NewGuid().ToString("N")});
            await auditDb.SaveChangesAsync();
            var snapshot=await review.ReviewPaymentSignalsAsync(signedForSignals,branch);
            var json=JsonSerializer.Serialize(snapshot);
            Check(snapshot is {AttemptCount:9,UnresolvedCount:1,PaymentsWithRepeatedDeclines:1,
                    NeedsManualReview:true,CanBlockAccount:false} &&
                  ids.All(id=>!json.Contains(id.ToString(),StringComparison.Ordinal)) &&
                  await auditDb.Set<PurchasePayment>().CountAsync(p=>ids.Contains(p.Id) && p.State==PaymentState.Received)==1,
                "payment signals count distinct ongoing issues, exclude recovered payments and out-of-window attempts, and change nothing");
            Check(await review.ReviewPaymentSignalsAsync(signedForSignals with {UserId=other},branch)==null &&
                  await review.ReviewPaymentSignalsAsync(signedForSignals with {ExpiresUtc=signalsNow},branch)==null &&
                  await review.ReviewPaymentSignalsAsync(signedForSignals,otherBranch)==null,
                "payment signal totals are unavailable to expired sessions and other branches");
            await auditTx.RollbackAsync();
        }


        var template=Guid.NewGuid();
        await v3.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT v3.ModelPromptVersions(Id,Purpose,Revision,TemplateArtifactId,TemplateDigest,CreatedUtc)
                VALUES({template},3,1,{Guid.NewGuid()},HASHBYTES('SHA2_256','sandbox-owner-draft-template'),{now})
            """);
        var settings=new SandboxRestaurantRouteSettings(v3,clock);
        var route=new RestaurantModelRouteDraft(branch,RestaurantModelPurpose.OwnerDraft,RestaurantModelProvider.LocalOllama,
            "fixture:owner-draft",template,null,null,0,60,0,0,0);
        Check(await settings.SaveAsync(signed,0,route)==SandboxRouteWrite.Saved,"owner draft model is saved in its own purpose");
        var draftAdapter=new RouteHelpAdapter(new(menu,4,0));
        var engine=new RestaurantSyntheticModelFallback(v3,core,clock,new(0,200),draftAdapter);
        var draftKey=Guid.NewGuid();
        var unauthorized=await engine.TryOwnerDraftAsync(foreign,branch,draftKey,RestaurantDraftKind.Menu);
        Check(unauthorized.State==SyntheticSuggestionState.Invalid&&draftAdapter.Models.Count==0,
            "owner draft verifies the branch owner before invoking any synthetic adapter");
        var scopedDraft=await engine.TryOwnerDraftAsync(signed,branch,draftKey,RestaurantDraftKind.Menu);
        Check(scopedDraft.State==SyntheticSuggestionState.Advised && scopedDraft.Review is {VerifiedPriceRial:1_270_000,CanPublish:false} &&
              (await engine.TryOwnerDraftAsync(signed,branch,draftKey,RestaurantDraftKind.Menu)).State==SyntheticSuggestionState.Duplicate &&
              draftAdapter.Models.SequenceEqual(["fixture:owner-draft"]),
            "model draft uses the saved free route, rechecks menu price and prevents duplicates");
        var adAdapter=new RouteHelpAdapter(new(advertisement,4,0));
        var adEngine=new RestaurantSyntheticModelFallback(v3,core,clock,new(0,200),adAdapter);
        var scopedAd=await adEngine.TryOwnerDraftAsync(signed,branch,Guid.NewGuid(),RestaurantDraftKind.Advertisement);
        var wrongKind=await adEngine.TryOwnerDraftAsync(signed,branch,Guid.NewGuid(),RestaurantDraftKind.Menu);
        Check(scopedAd.Review?.VerifiedDiscountBasisPoints==approved.DiscountBasisPoints &&
              wrongKind is {State:SyntheticSuggestionState.Handoff,Review:null} &&
              await core.Set<BranchOffer>().CountAsync()==offersBefore && await core.Set<Purchase>().CountAsync()==purchasesBefore,
            "model ad checks the approved discount and cannot substitute another purpose or publish");

    }
    private static void Check(bool success,string label)
    {
        if(!success)throw new InvalidOperationException(label);
        Console.WriteLine("PASS: "+label);
    }
}
