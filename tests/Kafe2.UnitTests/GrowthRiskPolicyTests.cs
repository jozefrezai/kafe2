using Kafe2.Application.Growth;
using Xunit;
namespace Kafe2.UnitTests;

public sealed class GrowthRiskPolicyTests
{
    [Theory]
    [InlineData(4,4,10,2500,RiskSuggestionOutcome.InsufficientEvidence)]
    [InlineData(100,24,10,2500,RiskSuggestionOutcome.BelowThreshold)]
    [InlineData(100,25,10,2500,RiskSuggestionOutcome.ReviewSuggested)]
    [InlineData(2,3,10,2500,RiskSuggestionOutcome.Invalid)]
    public void RiskSuggestionsOnlyUseValidSampleThreshold(long all,long bad,int min,int bps,RiskSuggestionOutcome expected)
    {
        var result=GrowthRiskPolicy.InvalidAdRatio(all,bad,min,bps);
        Assert.Equal(expected,result.Outcome);
        Assert.Equal(expected==RiskSuggestionOutcome.ReviewSuggested?"ad-invalid-ratio":null,result.ReasonCode);
    }
}

