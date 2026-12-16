using Kafe2.Application.Growth;
using Xunit;
namespace Kafe2.UnitTests;

public sealed class GrowthBranchMilestoneTests
{
    private static readonly DateTimeOffset Now=new(2026,12,14,9,0,0,TimeSpan.Zero);
    private static BranchMilestoneTerms Rule=>new(Guid.NewGuid(),BranchMilestoneKind.VisitCount,3,20000,14,Now.AddDays(-30),Now.AddDays(1));
    private static BranchVisitEvidence History=>new(2,18000,2000,Now.AddDays(-14),Now,true);
    [Fact]
    public void VisitAndSpendOnlyRewardTheThresholdCrossing()
    {
        var rule=Rule;
        Assert.True(BranchMilestonePolicy.Evaluate(rule,History).Award);
        Assert.False(BranchMilestonePolicy.Evaluate(rule,History with {EarlierConfirmedVisits=3}).Award);
        var spend=rule with {Kind=BranchMilestoneKind.NetSpend};
        Assert.True(BranchMilestonePolicy.Evaluate(spend,History).Award);
        Assert.False(BranchMilestonePolicy.Evaluate(spend,History with {CurrentNetRial=1999}).Award);
        Assert.False(BranchMilestonePolicy.Evaluate(spend,History with {EarlierNetRial=20000}).Award);
    }
    [Fact]
    public void AReturnNeedsPreviousVerifiedVisitAndStablePeriod()
    {
        var rule=Rule with {Kind=BranchMilestoneKind.ReturnAfterIdle};
        var a=BranchMilestonePolicy.Evaluate(rule,History);
        Assert.True(a.Award);
        Assert.Equal(a.StableEventKey,BranchMilestonePolicy.Evaluate(rule,History).StableEventKey);
        Assert.False(BranchMilestonePolicy.Evaluate(rule,History with {PreviousVisitUtc=null}).Award);
        Assert.False(BranchMilestonePolicy.Evaluate(rule,History with {ConfirmedAtThisBranch=false}).Award);
    }
}

