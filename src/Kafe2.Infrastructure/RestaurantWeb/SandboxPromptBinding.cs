using System.Security.Cryptography;
using System.Text;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

/// <summary>Bind the approved synthetic fixture bytes to the current scoped local route, without any model I/O.</summary>
public sealed class SandboxPromptBinding(KafeRestaurantWebDbContext db, TimeProvider clock)
{
    internal sealed record PromptMetadata(Guid TemplateArtifactId, byte[] TemplateDigest);

    public async Task<string?> RehearseAsync(OrganizationSessionPrincipal? actor, Guid branch,
        RestaurantModelPurpose purpose, Guid artifactId, string fixturePrompt, string fixtureInput,
        int outputTokenLimit, int reservedTotalTokens, CancellationToken ct=default)
    {
        if(artifactId==Guid.Empty || string.IsNullOrWhiteSpace(fixturePrompt) ||
            fixturePrompt.Length>4096 || Encoding.UTF8.GetByteCount(fixturePrompt)>4096)
            return null;

        var scoped = await new SandboxRestaurantRouteSettings(db, clock).ReadAsync(actor, branch, purpose, ct);
        if(scoped is null) return null;
        var meta = await db.Database.SqlQuery<PromptMetadata>($"""
            SELECT p.TemplateArtifactId,p.TemplateDigest
            FROM v3.ModelPromptVersions p
            JOIN v3.ModelProviderRevisions r ON r.PromptVersionId=p.Id AND r.Purpose=p.Purpose
            WHERE r.BranchId={branch} AND r.Purpose={(byte)purpose} AND r.ProviderCode='ollama'
                AND r.Revision={scoped.Revision} AND r.PromptVersionId={scoped.PromptRevisionId}
                AND r.SandboxOnly=1 AND r.SecretSlotId IS NULL AND r.DailyRialCap=0 AND r.MaxRialPerCall=0
                AND NOT EXISTS (SELECT 1 FROM v3.ModelProviderRevisions newer
                    WHERE newer.BranchId=r.BranchId AND newer.Purpose=r.Purpose
                    AND newer.ProviderCode=r.ProviderCode AND newer.Revision>r.Revision)
            """).SingleOrDefaultAsync(ct);
        if(meta is null || meta.TemplateArtifactId!=artifactId || meta.TemplateDigest is not {Length:32} ||
            !CryptographicOperations.FixedTimeEquals(meta.TemplateDigest,SHA256.HashData(Encoding.UTF8.GetBytes(fixturePrompt))))
            return null;

        var plan=RestaurantModelRoutingCatalog.Plan(new(branch,purpose,RestaurantModelProvider.LocalOllama,
            scoped.Model,scoped.PromptRevisionId,null,null,scoped.Priority,scoped.DailyUnits,0,0,0));
        return plan is null ? null : RestaurantModelRequestRehearsal.Build(plan,branch,purpose,scoped.PromptRevisionId,
            fixturePrompt,fixtureInput,outputTokenLimit,reservedTotalTokens);
    }
}
