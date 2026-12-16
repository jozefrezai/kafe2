using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

public enum SyntheticContentOutcome { Disabled, Forbidden, Invalid, Missing, SavedDraft, Published, Replayed }
public sealed record SyntheticContentResult(SyntheticContentOutcome Outcome,Guid? Id=null,int? Revision=null);

/// <summary>Local-only version and rollback proof for allowlisted, non-executable content and theme settings.</summary>
public sealed class SyntheticContentRevisionWriter(KafeGrowthDbContext db,TimeProvider clock)
{
    public async Task<SyntheticContentResult> SaveDraftAsync(Guid authenticatedActor,Guid? city,string key,bool theme,string payload,
        CancellationToken ct=default)
    {
        if(!Allowed())return new(SyntheticContentOutcome.Disabled);
        if(authenticatedActor==Guid.Empty||city==Guid.Empty||!ValidKey(key)||!ValidPayload(payload,theme))return new(SyntheticContentOutcome.Invalid);
        EnsureFresh();
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        if(!await HasPermission(authenticatedActor,city,ct))return new(SyntheticContentOutcome.Forbidden);
        var scope=city?.ToString("D")??"global";
        await LockScope(scope,key,theme,ct);
        var number=await db.Set<GrowthContentRevision>().Where(x=>x.ScopeKey==scope&&x.ContentKey==key&&x.IsTheme==theme)
            .Select(x=>(int?)x.Revision).MaxAsync(ct)??0;
        var revision=new GrowthContentRevision {Id=Guid.NewGuid(),CityId=city,ScopeKey=scope,ContentKey=key,IsTheme=theme,
            Revision=checked(number+1),PayloadJson=payload,Published=false,SavedById=authenticatedActor,SavedUtc=clock.GetUtcNow()};
        db.Add(revision);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(SyntheticContentOutcome.SavedDraft,revision.Id,revision.Revision);
    }

    public async Task<SyntheticContentResult> PublishExistingAsync(Guid authenticatedActor,Guid revisionId,CancellationToken ct=default)
    {
        if(!Allowed())return new(SyntheticContentOutcome.Disabled);
        if(authenticatedActor==Guid.Empty||revisionId==Guid.Empty)return new(SyntheticContentOutcome.Invalid);
        EnsureFresh();
        var binding=await db.Set<GrowthContentRevision>().AsNoTracking().Where(r=>r.Id==revisionId)
            .Select(x=>new{x.ScopeKey,x.ContentKey,x.IsTheme,x.CityId}).SingleOrDefaultAsync(ct);
        if(binding is null)return new(SyntheticContentOutcome.Missing);
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        if(!await HasPermission(authenticatedActor,binding.CityId,ct))return new(SyntheticContentOutcome.Forbidden);
        await LockScope(binding.ScopeKey,binding.ContentKey,binding.IsTheme,ct);
        var version=await db.Set<GrowthContentRevision>().SingleAsync(x=>x.Id==revisionId,ct);
        if(version.Published)return new(SyntheticContentOutcome.Replayed,version.Id,version.Revision);
        if(!ValidPayload(version.PayloadJson,version.IsTheme))return new(SyntheticContentOutcome.Invalid);
        await db.Set<GrowthContentRevision>().Where(x=>x.ScopeKey==binding.ScopeKey&&x.ContentKey==binding.ContentKey&&
            x.IsTheme==binding.IsTheme&&x.Published).ExecuteUpdateAsync(b=>b.SetProperty(x=>x.Published,false),ct);
        version.Published=true;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(SyntheticContentOutcome.Published,version.Id,version.Revision);
    }

    private async Task<bool> HasPermission(Guid actor,Guid? city,CancellationToken ct)
    {
        if(city.HasValue&&!await db.Set<V1CityReference>().AsNoTracking().AnyAsync(x=>x.Id==city.Value,ct))return false;
        return await db.Database.SqlQuery<int>($"""
            SELECT CASE WHEN EXISTS(
              SELECT 1 FROM dbo.ScopedRoleAssignments s JOIN dbo.RolePermissions p ON p.RoleId=s.RoleId
              WHERE s.UserId={actor} AND p.PermissionKey='Content.Publish' AND s.BranchId IS NULL
                    AND (s.CityId IS NULL OR s.CityId={city})
            ) THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(ct)==1;
    }

    private Task LockScope(string scope,string key,bool theme,CancellationToken ct)
    {
        var resource=$"kafe2:growth:content:{scope}:{theme}:{key}";
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            DECLARE @r int;
            EXEC @r=sys.sp_getapplock @Resource={resource},@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=5000;
            IF @r<0 THROW 51491,'Content version lock unavailable',1;
            """,ct);
    }
    private static bool ValidKey(string key)=>key?.Length is >=2 and <=80&&key.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_');
    private static bool ValidPayload(string payload,bool theme)
    {
        if(string.IsNullOrWhiteSpace(payload)||payload.Length>12000)return false;
        try
        {
            using var json=JsonDocument.Parse(payload,new JsonDocumentOptions{MaxDepth=4});
            if(json.RootElement.ValueKind!=JsonValueKind.Object)return false;
            var seen=new HashSet<string>();
            foreach(var item in json.RootElement.EnumerateObject())
            {
                if(!seen.Add(item.Name))return false;
                if(theme)
                {
                    if(item.Name is "primary" or "secondary" or "background" or "text")
                    {
                        if(item.Value.ValueKind!=JsonValueKind.String)return false;
                        var value=item.Value.GetString()!;
                        if(value.Length!=7||value[0]!='#'||!value[1..].All(char.IsAsciiHexDigit))return false;
                    }
                    else if(item.Name=="radius")
                    {
                        if(item.Value.ValueKind!=JsonValueKind.Number||!item.Value.TryGetInt32(out var n)||n is <0 or >32)return false;
                    }
                    else if(item.Name=="font")
                    {
                        if(item.Value.ValueKind!=JsonValueKind.String||item.Value.GetString() is not ("Vazirmatn" or "System"))return false;
                    }
                    else return false;
                }
                else
                {
                    if(item.Name is not ("title" or "description" or "headline" or "body")||item.Value.ValueKind!=JsonValueKind.String)return false;
                    var text=item.Value.GetString()!;
                    if(text.Length>4000||text.Contains('<')||text.Contains('>')||text.Any(c=>char.IsControl(c)&&c is not '\n' and not '\r' and not '\t'))
                        return false;
                }
            }
            return theme?seen.Contains("primary")&&seen.Contains("background")&&seen.Contains("text"):seen.Contains("title");
        }
        catch(JsonException){return false;}
    }
    private void EnsureFresh()
    {
        if(db.Database.CurrentTransaction is not null||db.ChangeTracker.Entries().Any())throw new InvalidOperationException("Use a fresh growth context.");
    }
    private bool Allowed()
    {
        if(!OperatingSystem.IsWindows()||!db.Database.IsSqlServer()||db.Database.GetDbConnection() is not SqlConnection c)return false;
        var x=new SqlConnectionStringBuilder(c.ConnectionString);
        return x.IntegratedSecurity&&x.DataSource.Equals(@"(localdb)\MSSQLLocalDB",StringComparison.OrdinalIgnoreCase)&&
            string.IsNullOrEmpty(x.AttachDBFilename)&&System.Text.RegularExpressions.Regex.IsMatch(x.InitialCatalog,@"\AKafe2_(?:Demo|Test_Phase01)_[a-f0-9]{12}\z");
    }
}

