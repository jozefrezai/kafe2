using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;
using Kafe2.Web.Api;
using Microsoft.AspNetCore.DataProtection;

internal static class ReviewReceiptProof
{
    internal static void Run(Action<bool,string> check)
    {
        var start=new DateTimeOffset(2026,12,16,12,0,0,TimeSpan.Zero);
        var clock=new ReviewClock(start);
        var keys=new EphemeralDataProtectionProvider();
        var service=new RestaurantOfferReviewReceipt(keys,clock);
        var branch=Guid.NewGuid();
        var actor=new CustomerSessionPrincipal(Guid.NewGuid(),start.AddMinutes(10));
        var fact=new ModelOfferFact(branch,Guid.NewGuid(),"شعبه",2000,6_400_000,start.AddHours(1));
        var receipt=service.Issue(actor,branch,fact,2,8_000_000);
        var reviewed=service.Read(actor,branch,receipt);
        check(reviewed is {Guests:2,CreditRial:8_000_000,ReviewedTotalRial:6_400_000} &&
            reviewed.OfferId==fact.OfferId && reviewed.StartsUtc==fact.StartsUtc &&
            reviewed.RequestKey==service.Read(actor,branch,receipt)?.RequestKey,
            "server-protected reviewed credit binds the exact amounts and uses a stable request key");
        check(service.Read(actor with {CustomerId=Guid.NewGuid()},branch,receipt) is null &&
            service.Read(actor,Guid.NewGuid(),receipt) is null &&
            service.Issue(actor,Guid.NewGuid(),fact,2,8_000_000) is null,
            "reviewed credit cannot cross customer or branch scope");
        check(receipt is not null && service.Read(actor,branch,(receipt[0]=='A'?'B':'A')+receipt[1..]) is null &&
            service.Read(actor,branch,new string('X',1025)) is null &&
            new RestaurantOfferReviewReceipt(new EphemeralDataProtectionProvider(),clock).Read(actor,branch,receipt) is null,
            "review receipt rejects a changed, overlong or differently protected value");
        check(service.Issue(actor,branch,fact with {IndicativeRial=9_000_000},2,8_000_000) is null &&
            service.Issue(actor,branch,fact,0,8_000_000) is null &&
            service.Read(actor with {ExpiresUtc=start},branch,receipt) is null,
            "invalid quote amounts, party size and expired sessions cannot authorize acceptance");
        var brief=actor with {ExpiresUtc=start.AddSeconds(25)};
        var shortReceipt=service.Issue(brief,branch,fact,2,8_000_000);
        clock.Now=start.AddSeconds(25);
        check(shortReceipt is not null && service.Read(actor,branch,shortReceipt) is null &&
            service.Read(actor,branch,receipt) is not null,
            "renewing a session cannot extend a review issued under an earlier expiry");
        clock.Now=start.AddMinutes(2);
        check(service.Read(actor,branch,receipt) is null,"review receipt expires at exactly two minutes");
    }

    private sealed class ReviewClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; }=now;
        public override DateTimeOffset GetUtcNow()=>Now;
    }
}
