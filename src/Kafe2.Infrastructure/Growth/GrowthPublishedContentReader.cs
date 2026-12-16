using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

public sealed record PublicHelpAnswer(string Question,string Answer);
public sealed record PublicHelpDirectory(string? ConfiguredSupportPhone,IReadOnlyList<PublicHelpAnswer> Faq);
public sealed record PublishedGrowthContent(string ContentKey,int Revision,string PayloadJson);

public sealed class GrowthPublishedContentReader(KafeGrowthDbContext db)
{
    public Task<PublishedGrowthContent?> ThemeAsync(Guid? city,string key,CancellationToken ct=default)
    {
        if(city==Guid.Empty||string.IsNullOrWhiteSpace(key)||key.Length>80)return Task.FromResult<PublishedGrowthContent?>(null);
        return db.Set<GrowthContentRevision>().AsNoTracking().Where(x=>x.Published&&x.IsTheme&&
            x.ContentKey==key&&(x.CityId==null||x.CityId==city)).OrderByDescending(x=>x.CityId.HasValue)
            .Select(x=>new PublishedGrowthContent(x.ContentKey,x.Revision,x.PayloadJson)).FirstOrDefaultAsync(ct);
    }

    public async Task<PublicHelpDirectory> HelpAsync(Guid? city,CancellationToken ct=default)
    {
        if(city==Guid.Empty)return new(null,[]);
        var sources=await db.Set<GrowthContentRevision>().AsNoTracking().Where(x=>x.Published&&!x.IsTheme&&
            (x.CityId==null||x.CityId==city)&&(x.ContentKey=="support-phone"||x.ContentKey.StartsWith("faq-")))
            .OrderBy(x=>x.ContentKey).ThenByDescending(x=>x.CityId.HasValue)
            .Select(x=>new{x.ContentKey,x.PayloadJson}).Take(200).ToListAsync(ct);
        var faq=new List<PublicHelpAnswer>();
        string? phone=null;
        foreach(var group in sources.GroupBy(e=>e.ContentKey))
        {
            foreach(var source in group)
            {
                try
                {
                    using var content=JsonDocument.Parse(source.PayloadJson);
                    if(!content.RootElement.TryGetProperty("title",out var a)||!content.RootElement.TryGetProperty("body",out var b)||
                       a.ValueKind!=JsonValueKind.String||b.ValueKind!=JsonValueKind.String)continue;
                    var answer=b.GetString()!;
                    if(string.IsNullOrWhiteSpace(answer)||answer.Contains('<')||answer.Contains('>'))continue;
                    if(source.ContentKey=="support-phone")
                    {
                        if(answer.Length is >=8 and <=16 && answer[0]=='+'&&answer[1..].All(char.IsAsciiDigit))
                        {phone=answer;break;}
                    }
                    else {faq.Add(new(a.GetString()!,answer));break;}
                }
                catch(JsonException){/* malformed saved revisions never reach the public directory */}
            }
        }
        return new(phone,faq);
    }
}

public enum SyntheticVenueMediaOutcome { Disabled, Missing, Forbidden, Replayed, Approved, Rejected }
public sealed class SyntheticVenueMediaReviewWriter(KafeGrowthDbContext db,TimeProvider clock)
{
    public async Task<SyntheticVenueMediaOutcome> DecideAsync(Guid actor,Guid mediaId,bool approve,CancellationToken ct=default)
    {
        if(!Allowed())return SyntheticVenueMediaOutcome.Disabled;
        if(actor==Guid.Empty||mediaId==Guid.Empty)return SyntheticVenueMediaOutcome.Missing;
        if(db.Database.CurrentTransaction is not null||db.ChangeTracker.Entries().Any())throw new InvalidOperationException("Use a fresh growth context.");
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        var id=await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM v2.BranchMediaAssets WITH (UPDLOCK,HOLDLOCK) WHERE Id={mediaId}
            """).SingleOrDefaultAsync(ct);
        if(id!=mediaId)return SyntheticVenueMediaOutcome.Missing;
        var media=await db.Set<BranchMediaAsset>().SingleAsync(m=>m.Id==id,ct);
        var allowed=await db.Database.SqlQuery<int>($"""
            SELECT CASE WHEN EXISTS(
              SELECT 1 FROM dbo.Branches b JOIN dbo.ScopedRoleAssignments s ON s.UserId={actor}
              JOIN dbo.RolePermissions p ON p.RoleId=s.RoleId
              WHERE b.Id={media.BranchId} AND p.PermissionKey='Media.Review' AND
                 (s.BranchId=b.Id OR (s.BranchId IS NULL AND (s.CityId=b.CityId OR s.CityId IS NULL)))
            ) THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(ct);
        if(allowed!=1)return SyntheticVenueMediaOutcome.Forbidden;
        var desired=approve?VenueMediaReview.Approved:VenueMediaReview.Rejected;
        if(media.Review==desired)return SyntheticVenueMediaOutcome.Replayed;
        if(media.Review!=VenueMediaReview.Pending)return SyntheticVenueMediaOutcome.Forbidden;
        media.Review=desired;media.ReviewedById=actor;media.ReviewedUtc=clock.GetUtcNow();
        await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
        return approve?SyntheticVenueMediaOutcome.Approved:SyntheticVenueMediaOutcome.Rejected;
    }
    private bool Allowed()
    {
        if(!OperatingSystem.IsWindows()||!db.Database.IsSqlServer()||db.Database.GetDbConnection() is not SqlConnection c)return false;
        var x=new SqlConnectionStringBuilder(c.ConnectionString);
        return x.IntegratedSecurity&&x.DataSource.Equals(@"(localdb)\MSSQLLocalDB",StringComparison.OrdinalIgnoreCase)&&
            string.IsNullOrEmpty(x.AttachDBFilename)&&System.Text.RegularExpressions.Regex.IsMatch(x.InitialCatalog,@"\AKafe2_(?:Demo|Test_Phase01)_[a-f0-9]{12}\z");
    }
}

