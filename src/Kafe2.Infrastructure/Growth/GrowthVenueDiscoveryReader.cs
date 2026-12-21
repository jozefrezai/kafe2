using System.Data;
using System.Text;
using System.Text.Json;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

public enum SyntheticCityOutcome { Disabled, Invalid, Forbidden, Replayed, Created }
public sealed record SyntheticCityResult(SyntheticCityOutcome Outcome,Guid? CityId=null);
public sealed class SyntheticCityDirectoryWriter(KafeDbContext db)
{
    public async Task<SyntheticCityResult> CreateAsync(Guid actor,string name,string zoneId,CancellationToken ct=default)
    {
        if(!Allowed())return new(SyntheticCityOutcome.Disabled);
        if(actor==Guid.Empty||string.IsNullOrWhiteSpace(name)||string.IsNullOrWhiteSpace(zoneId)||zoneId.Length>80)
            return new(SyntheticCityOutcome.Invalid);
        var normalized=name.Trim().Normalize(NormalizationForm.FormKC).Replace('ي','ی').Replace('ك','ک');
        if(normalized.Length>100||normalized.Any(char.IsControl))return new(SyntheticCityOutcome.Invalid);
        try{_ = TimeZoneInfo.FindSystemTimeZoneById(zoneId);}
        catch(TimeZoneNotFoundException){return new(SyntheticCityOutcome.Invalid);}
        catch(InvalidTimeZoneException){return new(SyntheticCityOutcome.Invalid);}
        if(db.Database.CurrentTransaction is not null||db.ChangeTracker.Entries().Any())throw new InvalidOperationException("Use a fresh city context.");
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        var authorized=await db.Database.SqlQuery<int>($"""
            SELECT CASE WHEN EXISTS(
              SELECT 1 FROM dbo.ScopedRoleAssignments s JOIN dbo.RolePermissions p ON p.RoleId=s.RoleId
              WHERE s.UserId={actor} AND s.CityId IS NULL AND s.BranchId IS NULL AND p.PermissionKey='Regions.Configure'
            ) THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(ct);
        if(authorized!=1)return new(SyntheticCityOutcome.Forbidden);
        var lockKey="kafe2:growth:city:"+normalized.ToUpperInvariant();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DECLARE @result int;
            EXEC @result=sys.sp_getapplock @Resource={lockKey},@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=5000;
            IF @result<0 THROW 51493,'City name lock unavailable',1;
            """,ct);
        var known=await db.Cities.AsNoTracking().Where(c=>c.Name==normalized).OrderBy(c=>c.Id).Take(2).ToListAsync(ct);
        if(known.Count>0)return known.Count==1&&known[0].TimeZoneId==zoneId
            ?new(SyntheticCityOutcome.Replayed,known[0].Id):new(SyntheticCityOutcome.Invalid);
        var row=new City {Id=Guid.NewGuid(),Name=normalized,TimeZoneId=zoneId};
        db.Add(row);await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
        return new(SyntheticCityOutcome.Created,row.Id);
    }

    private bool Allowed()
    {
        if(!OperatingSystem.IsWindows()||!db.Database.IsSqlServer()||db.Database.GetDbConnection() is not SqlConnection c)return false;
        var x=new SqlConnectionStringBuilder(c.ConnectionString);
        return x.IntegratedSecurity&&x.DataSource.Equals(@"(localdb)\MSSQLLocalDB",StringComparison.OrdinalIgnoreCase)&&
            string.IsNullOrEmpty(x.AttachDBFilename)&&System.Text.RegularExpressions.Regex.IsMatch(x.InitialCatalog,@"\AKafe2_(?:Demo|Test_Phase01)_[a-f0-9]{12}\z");
    }
}
public sealed class GrowthVenueDiscoveryCard
{
    public Guid Id {get;set;}
    public string Name {get;set;}="";
    public string Address {get;set;}="";
    public string? ProfileSlug {get;set;}
    public string? PublicDescription {get;set;}
}
public sealed record GrowthPublicMedia(Guid Id,VenueMediaKind Kind,string? AlternativeText,int? DurationSeconds);

/// <summary>Returns approved public fields only; stored media references, private identity and drafts are excluded.</summary>
public sealed class GrowthVenueDiscoveryReader(KafeGrowthDbContext db)
{
    public async Task<IReadOnlyList<GrowthVenueDiscoveryCard>> SearchAsync(Guid city,Guid? area,IReadOnlyCollection<Guid> requiredFacilities,
        CancellationToken ct=default)
    {
        if(city==Guid.Empty||area==Guid.Empty||requiredFacilities.Count>12||requiredFacilities.Any(p=>p==Guid.Empty))
            return [];
        var filters=JsonSerializer.Serialize(requiredFacilities.Distinct());
        return await db.Database.SqlQuery<GrowthVenueDiscoveryCard>($"""
            SELECT TOP(80) b.Id,b.Name,b.Address,p.ProfileSlug,p.PublicDescription
            FROM dbo.Branches b JOIN v2.BranchGeoProfiles p ON p.BranchId=b.Id AND p.CityId=b.CityId
            WHERE b.CityId={city} AND b.IsSuspended=0 AND b.BusinessReview=1 AND b.OwnerAcceptance=1 AND b.MapReview=1
             AND b.Latitude IS NOT NULL AND b.Longitude IS NOT NULL
             AND ({area} IS NULL OR (p.AreaId={area} AND EXISTS(SELECT 1 FROM v2.LocalAreas a WHERE a.Id=p.AreaId AND a.CityId=b.CityId AND a.Enabled=1)))
             AND NOT EXISTS(SELECT 1 FROM OPENJSON({filters}) j WHERE NOT EXISTS(
                  SELECT 1 FROM v2.BranchFacilities x JOIN v2.VenueFacilities f ON f.Id=x.FacilityId AND f.Enabled=1
                   WHERE x.BranchId=b.Id AND x.FacilityId=TRY_CONVERT(uniqueidentifier,j.[value])))
            ORDER BY b.Name,b.Id
            """).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<GrowthPublicMedia>> MediaAsync(Guid branch,CancellationToken ct=default)
    {
        if(branch==Guid.Empty)return [];
        var approved=await db.Database.SqlQuery<int>($"""
            SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.Branches WHERE Id={branch} AND IsSuspended=0 AND BusinessReview=1 AND OwnerAcceptance=1 AND MapReview=1)
            THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(ct);
        if(approved!=1)return [];
        return await db.Set<BranchMediaAsset>().AsNoTracking().Where(m=>m.BranchId==branch&&m.Review==VenueMediaReview.Approved)
            .OrderBy(x=>x.Position).ThenBy(x=>x.Id).Take(20)
            .Select(x=>new GrowthPublicMedia(x.Id,x.Kind,x.AlternativeText,x.DurationSeconds)).ToListAsync(ct);
    }
}

