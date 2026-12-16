using System.Security.Cryptography;
using System.Text;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

/// <summary>Bind the approved synthetic fixture bytes to the current scoped local route, without any model I/O.</summary>
public sealed class SandboxPromptBinding(KafeRestaurantWebDbContext db, TimeProvider clock)
{
    internal sealed record PromptMetadata(Guid PromptRevisionId, Guid TemplateArtifactId,
        byte[] TemplateDigest, string Model, byte Priority, long DailyUnits);

    public async Task<string?> RehearseAsync(OrganizationSessionPrincipal? actor, Guid branch,
        RestaurantModelPurpose purpose, Guid artifactId, string fixturePrompt, string fixtureInput,
        int outputTokenLimit, int reservedTotalTokens, CancellationToken ct=default)
    {
        SyntheticModelBudget.RequireFixture(db);
        var now=clock.GetUtcNow();
        if(actor is null || actor.UserId==Guid.Empty || actor.ExpiresUtc<=now || branch==Guid.Empty ||
            !Enum.IsDefined(purpose) || artifactId==Guid.Empty || string.IsNullOrWhiteSpace(fixturePrompt) ||
            fixturePrompt.Length>4096)
            return null;

        var utf8=new UTF8Encoding(false,true);
        byte[] approvedBytes;
        try { approvedBytes=utf8.GetBytes(fixturePrompt); }
        catch(EncoderFallbackException) { return null; }
        if(approvedBytes.Length>4096) return null;

        // Authorize and resolve the current prompt/model in one statement. Never trust a previous read
        // of ownership or fall back to an older version after an ineligible revision has replaced it.
        var meta = await db.Database.SqlQuery<PromptMetadata>($"""
            SELECT p.Id AS PromptRevisionId,p.TemplateArtifactId,p.TemplateDigest,
                r.ModelCode AS Model,r.Priority,r.DailyUnitCap AS DailyUnits
            FROM v3.ModelProviderRevisions r
            JOIN v3.ModelPromptVersions p ON p.Id=r.PromptVersionId AND p.Purpose=r.Purpose
            JOIN dbo.Branches b ON b.Id=r.BranchId JOIN dbo.Businesses z ON z.Id=b.BusinessId
            JOIN dbo.AspNetUsers u ON u.Id=z.OwnerId
            WHERE r.BranchId={branch} AND r.Purpose={(byte)purpose} AND r.ProviderCode='ollama'
                AND r.SandboxOnly=1 AND r.SecretSlotId IS NULL AND r.DailyRialCap=0 AND r.MaxRialPerCall=0
                AND z.Type=2 AND u.Id={actor.UserId} AND u.TwoFactorEnabled=1 AND (u.LockoutEnd IS NULL OR u.LockoutEnd<={now})
                AND b.BusinessReview=1 AND b.OwnerAcceptance=1 AND b.MapReview=1
                AND NOT EXISTS (SELECT 1 FROM v3.ModelProviderRevisions newer
                    WHERE newer.BranchId=r.BranchId AND newer.Purpose=r.Purpose
                    AND newer.ProviderCode=r.ProviderCode AND newer.Revision>r.Revision)
            """).SingleOrDefaultAsync(ct);
        if(meta is null || meta.TemplateArtifactId!=artifactId || meta.TemplateDigest is not {Length:32} ||
            !CryptographicOperations.FixedTimeEquals(meta.TemplateDigest,SHA256.HashData(approvedBytes)))
            return null;

        var plan=RestaurantModelRoutingCatalog.Plan(new(branch,purpose,RestaurantModelProvider.LocalOllama,
            meta.Model,meta.PromptRevisionId,null,null,meta.Priority,meta.DailyUnits,0,0,0));
        return plan is null ? null : RestaurantModelRequestRehearsal.Build(plan,branch,purpose,meta.PromptRevisionId,
            fixturePrompt,fixtureInput,outputTokenLimit,reservedTotalTokens);
    }
}
