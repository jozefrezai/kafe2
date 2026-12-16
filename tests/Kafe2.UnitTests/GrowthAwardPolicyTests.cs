using Kafe2.Application.Growth;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class GrowthAwardPolicyTests
{
    private static readonly DateTimeOffset Time=new(2026,12,14,9,0,0,TimeSpan.Zero);
    private static GrowthAwardTerms Rule=>new(true,Time,Time.AddDays(-1),null,null,1500,100,1000);
    private static GrowthSaleBasis Sale()
    {
        var purchase=Guid.NewGuid();
        return new(purchase,Guid.NewGuid(),1234,1000,Time,true,purchase);
    }

    [Fact]
    public void ConfirmedSaleUsesAuthoritativeBasisAndExactRounding()
    {
        Assert.Equal(new GrowthAwardResult(GrowthAwardOutcome.Awarded,185),GrowthAwardPolicy.ForSale(GrowthAwardKind.PlatformClub,Rule,Sale()));
        Assert.Equal(new GrowthAwardResult(GrowthAwardOutcome.Awarded,1000),GrowthAwardPolicy.ForSale(GrowthAwardKind.PlatformClub,Rule,
            Sale() with {EligibleNetRial=long.MaxValue}));
        Assert.Equal(GrowthAwardOutcome.InsufficientFunding,GrowthAwardPolicy.ForSale(GrowthAwardKind.PlatformClub,Rule,
            Sale() with {AuthorizedFundingRial=184}).Outcome);
        Assert.Equal(GrowthAwardOutcome.MinimumNotMet,GrowthAwardPolicy.ForSale(GrowthAwardKind.PlatformClub,Rule,
            Sale() with {EligibleNetRial=99}).Outcome);
    }

    [Fact]
    public void OldUnconfirmedAndNonFirstSalesAreNotAwarded()
    {
        var sale=Sale();
        Assert.Equal(GrowthAwardOutcome.Disabled,GrowthAwardPolicy.ForSale(GrowthAwardKind.PlatformClub,Rule with {Enabled=false},sale).Outcome);
        Assert.Equal(GrowthAwardOutcome.BeforeActivation,GrowthAwardPolicy.ForSale(GrowthAwardKind.PlatformClub,Rule,sale with {FinalizedUtc=Time.AddTicks(-1)}).Outcome);
        Assert.Equal(GrowthAwardOutcome.UnverifiedSale,GrowthAwardPolicy.ForSale(GrowthAwardKind.PlatformClub,Rule,sale with {ConfirmedAndClosed=false}).Outcome);
        Assert.Equal(GrowthAwardOutcome.WrongOrder,GrowthAwardPolicy.ForSale(GrowthAwardKind.ReferralRecipient,Rule,sale with {FirstEligiblePurchaseId=Guid.NewGuid()}).Outcome);
        Assert.Equal(GrowthAwardOutcome.Awarded,GrowthAwardPolicy.ForSale(GrowthAwardKind.ReferralSender,Rule,sale).Outcome);
        Assert.NotEqual(GrowthAwardPolicy.SaleEvent(sale.PurchaseId,GrowthAwardKind.ReferralSender),
            GrowthAwardPolicy.SaleEvent(sale.PurchaseId,GrowthAwardKind.ReferralRecipient));
    }

    [Fact]
    public void BirthdayIsOffUntilExplicitActivationAndUsesOneNamedPeriod()
    {
        var fixedTerms=Rule with {FixedRial=500,BasisPoints=null};
        Assert.Equal(GrowthAwardOutcome.Disabled,GrowthAwardPolicy.Birthday(fixedTerms with {Enabled=false},Time,true,500).Outcome);
        Assert.Equal(GrowthAwardOutcome.WrongOrder,GrowthAwardPolicy.Birthday(fixedTerms,Time,false,500).Outcome);
        Assert.Equal(500,GrowthAwardPolicy.Birthday(fixedTerms,Time,true,500).Rial);
        Assert.Equal("growth:v1:birthday:1405",GrowthAwardPolicy.BirthdayEvent(1405));
        Assert.NotEqual(GrowthAwardPolicy.BirthdayEvent(1405),GrowthAwardPolicy.BirthdayEvent(1406));
    }
}

