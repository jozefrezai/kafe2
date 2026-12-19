using System.Text;
using System.Text.Json;

namespace Kafe2.Infrastructure.RestaurantWeb;

/// <summary>Builds a credential-free fixture for the common model protocol. Never performs I/O.</summary>
public static class RestaurantModelRequestRehearsal
{
    public static string? Build(RestaurantModelRoutePlan plan, Guid branchId, RestaurantModelPurpose purpose,
        Guid promptRevisionId, string approvedFixturePrompt, string fixtureInput, int outputTokenLimit,
        int reservedTotalTokens)
    {
        var canonical=RestaurantModelRoutingCatalog.Plan(plan.Draft);
        if(canonical is null || plan.Address is not {IsAbsoluteUri:true} || !string.Equals(canonical.Address.AbsoluteUri,plan.Address.OriginalString,StringComparison.Ordinal) ||
            plan.Draft.BranchId!=branchId || plan.Draft.Purpose!=purpose || plan.Draft.PromptRevisionId!=promptRevisionId ||
            !ValidText(approvedFixturePrompt,4096) || !ValidText(fixtureInput,2048) ||
            outputTokenLimit is <1 or >512 || reservedTotalTokens is <2 or >65536 ||
            reservedTotalTokens>plan.Draft.DailyUnits || outputTokenLimit>=reservedTotalTokens)
            return null;

        return JsonSerializer.Serialize(new
        {
            model=plan.Draft.Model,
            messages=new[]
            {
                new {role="system",content=approvedFixturePrompt},
                new {role="user",content=fixtureInput}
            },
            stream=false,
            max_tokens=outputTokenLimit
        });
    }

    internal static bool ValidText(string? text,int maxBytes)
    {
        if(string.IsNullOrWhiteSpace(text) || text.Length>maxBytes ||
            text.Any(c=>char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
            return false;
        try { return StrictUtf8.GetByteCount(text)<=maxBytes; }
        catch(EncoderFallbackException) { return false; }
    }

    private static readonly UTF8Encoding StrictUtf8=new(false,true);
}
