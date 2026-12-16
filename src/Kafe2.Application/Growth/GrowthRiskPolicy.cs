using System.Numerics;

namespace Kafe2.Application.Growth;

public enum RiskSuggestionOutcome { Invalid, InsufficientEvidence, BelowThreshold, ReviewSuggested }
public sealed record RiskSuggestion(RiskSuggestionOutcome Outcome,string? ReasonCode=null,int? Severity=null);

/// <summary>Produces a review suggestion only. It cannot change a user's account or outlet state.</summary>
public static class GrowthRiskPolicy
{
    public static RiskSuggestion InvalidAdRatio(long validatedEvents,long invalidEvents,int minSample,int thresholdBasisPoints)
    {
        if(validatedEvents<0||invalidEvents<0||invalidEvents>validatedEvents||minSample<5||thresholdBasisPoints is <1 or >10000)
            return new(RiskSuggestionOutcome.Invalid);
        if(validatedEvents<minSample)return new(RiskSuggestionOutcome.InsufficientEvidence);
        if((BigInteger)invalidEvents*10000<(BigInteger)validatedEvents*thresholdBasisPoints)
            return new(RiskSuggestionOutcome.BelowThreshold);
        return new(RiskSuggestionOutcome.ReviewSuggested,"ad-invalid-ratio",3);
    }
}

