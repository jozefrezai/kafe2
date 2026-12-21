using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

public sealed record PublicFestivalBranch(Guid BranchId,string Name);
public sealed record PublicFestivalPage(string Slug,DateTimeOffset StartsUtc,DateTimeOffset EndsUtc,long MinimumOrderRial,
    IReadOnlyList<PublicFestivalBranch> ParticipatingBranches);
public sealed record SeoFields(string Title,string? Description);

/// <summary>Read models for phase 07 pages. Shows active public programs, never a private budget or internal decision.</summary>
public sealed class GrowthPublicPromotionReader(KafeGrowthDbContext db,TimeProvider clock)
{
    public async Task<PublicFestivalPage?> FindFestivalAsync(Guid city,string slug,CancellationToken ct=default)
    {
        if(city==Guid.Empty||!CleanSlug(slug))return null;
        var now=clock.GetUtcNow();
        if(!await db.FeatureActivations.AsNoTracking().AnyAsync(x=>x.Feature==GrowthFeature.Festivals&&x.Enabled,ct))return null;
        var campaign=await db.Set<FestivalCampaign>().AsNoTracking().SingleOrDefaultAsync(c=>
            c.CityId==city&&c.Slug==slug&&c.Enabled&&c.StartsUtc<=now&&c.EndsUtc>now,ct);
        if(campaign is null)return null;
        var list=await db.Database.SqlQuery<PublicFestivalBranch>($"""
            SELECT TOP(80) b.Id AS BranchId,b.Name
            FROM dbo.Branches b JOIN v2.FestivalMemberships m ON m.BranchId=b.Id
            WHERE m.FestivalId={campaign.Id} AND m.Status={(int)FestivalJoinState.Approved}
             AND b.CityId={campaign.CityId} AND b.OwnerAcceptance=1 AND b.IsSuspended=0 AND b.BusinessReview=1 AND b.MapReview=1
            ORDER BY b.Name,b.Id
            """).ToListAsync(ct);
        return new(campaign.Slug,campaign.StartsUtc,campaign.EndsUtc,campaign.MinimumOrderRial,list);
    }

    public async Task<SeoFields?> FindSeoAsync(Guid? city,string slug,CancellationToken ct=default)
    {
        if(city==Guid.Empty||!CleanSlug(slug))return null;
        var key="seo-"+slug;
        var payloads=await db.Set<GrowthContentRevision>().AsNoTracking()
            .Where(x=>x.Published&&!x.IsTheme&&x.ContentKey==key&&(x.CityId==null||x.CityId==city))
            .OrderByDescending(x=>x.CityId.HasValue).Select(x=>x.PayloadJson).Take(2).ToListAsync(ct);
        foreach(var payload in payloads)
        {
            try
            {
                using var document=JsonDocument.Parse(payload);
                var part=document.RootElement;
                if(part.ValueKind!=JsonValueKind.Object||!part.TryGetProperty("title",out var t)||t.ValueKind!=JsonValueKind.String)continue;
                var title=t.GetString()!;
                if(!TextSafe(title,130))continue;
                var description=part.TryGetProperty("description",out var d)&&d.ValueKind==JsonValueKind.String?d.GetString():null;
                if(description is not null&&!TextSafe(description,400))description=null;
                return new(title,description);
            }
            catch(JsonException){/* untrusted historical drafts do not become metadata */}
        }
        return null;
    }

    private static bool CleanSlug(string slug)=>slug?.Length is >=2 and <=70 &&
        slug.All(c=>c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-');
    private static bool TextSafe(string value,int maximum)=>!string.IsNullOrWhiteSpace(value)&&value.Length<=maximum&&
        !value.Any(c=>c is '<' or '>'||char.IsControl(c));
}

