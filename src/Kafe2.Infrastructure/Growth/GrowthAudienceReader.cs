using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

public enum GrowthAudienceMatch { None, Favorite, StoredArea, StoredRadius }

/// <summary>Matches public branches against an explicitly saved area or favorites; never requests live device location.</summary>
public sealed class GrowthAudienceReader(KafeGrowthDbContext db)
{
    private sealed class Venue
    {
        public Guid CityId {get;set;}
        public Guid? AreaId {get;set;}
        public decimal Latitude {get;set;}
        public decimal Longitude {get;set;}
        public int Favorite {get;set;}
    }

    public async Task<GrowthAudienceMatch> MatchBranchAsync(Guid authenticatedCustomer,Guid publicBranch,CancellationToken ct=default)
    {
        if(authenticatedCustomer==Guid.Empty||publicBranch==Guid.Empty)return GrowthAudienceMatch.None;
        var branch=await db.Database.SqlQuery<Venue>($"""
            SELECT b.CityId,p.AreaId,b.Latitude,b.Longitude,
                   CASE WHEN EXISTS(SELECT 1 FROM dbo.FavoriteBranches f WHERE f.CustomerId={authenticatedCustomer} AND f.BranchId=b.Id)
                        THEN 1 ELSE 0 END AS Favorite
            FROM dbo.Branches b LEFT JOIN v2.BranchGeoProfiles p ON p.BranchId=b.Id AND p.CityId=b.CityId
            WHERE b.Id={publicBranch} AND b.IsSuspended=0 AND b.BusinessReview=1 AND b.OwnerAcceptance=1 AND b.MapReview=1
                  AND b.Latitude IS NOT NULL AND b.Longitude IS NOT NULL
            """).SingleOrDefaultAsync(ct);
        if(branch is null)return GrowthAudienceMatch.None;
        if(branch.Favorite==1)return GrowthAudienceMatch.Favorite;
        var preferences=await db.Set<CustomerGrowthPreferences>().AsNoTracking().SingleOrDefaultAsync(x=>x.CustomerId==authenticatedCustomer,ct);
        if(preferences?.SavedAreaId is not { } saved)return GrowthAudienceMatch.None;
        var area=await db.Set<LocalArea>().AsNoTracking().SingleOrDefaultAsync(a=>a.Id==saved&&a.CityId==branch.CityId&&a.Enabled,ct);
        if(area is null)return GrowthAudienceMatch.None;
        if(preferences.RadiusMeters is not { } radius)return branch.AreaId==saved?GrowthAudienceMatch.StoredArea:GrowthAudienceMatch.None;
        if(!Center(area.BoundaryGeoJson,out var center)||branch.Latitude is < -90 or >90||branch.Longitude is < -180 or >180)
            return GrowthAudienceMatch.None;
        return Metric(center.Lat,center.Lon,(double)branch.Latitude,(double)branch.Longitude)<=radius
            ?GrowthAudienceMatch.StoredRadius:GrowthAudienceMatch.None;
    }

    private static bool Center(string? json,out (double Lat,double Lon) result)
    {
        result=default;
        if(string.IsNullOrWhiteSpace(json)||json.Length>200000)return false;
        try
        {
            using var doc=JsonDocument.Parse(json,new JsonDocumentOptions{MaxDepth=12});
            var source=doc.RootElement;
            if(source.ValueKind!=JsonValueKind.Object||!source.TryGetProperty("type",out var type)||type.ValueKind!=JsonValueKind.String||
                !source.TryGetProperty("coordinates",out var data)||data.ValueKind!=JsonValueKind.Array)return false;
            if(type.GetString()=="Point")return Position(data,out result);
            if(type.GetString()!="Polygon"||data.GetArrayLength()==0||data[0].ValueKind!=JsonValueKind.Array)return false;
            var count=data[0].GetArrayLength();
            if(count is <4 or >2500)return false;
            double lat=0,lon=0;
            foreach(var value in data[0].EnumerateArray())
            {
                if(!Position(value,out var p))return false;
                lat+=p.Lat;lon+=p.Lon;
            }
            result=(lat/count,lon/count);
            return true;
        }
        catch(JsonException){return false;}
    }

    private static bool Position(JsonElement data,out (double Lat,double Lon) point)
    {
        point=default;
        if(data.ValueKind!=JsonValueKind.Array||data.GetArrayLength()<2||data[0].ValueKind!=JsonValueKind.Number||
            data[1].ValueKind!=JsonValueKind.Number||!data[0].TryGetDouble(out var x)||!data[1].TryGetDouble(out var y)||
            !double.IsFinite(x)||!double.IsFinite(y)||x is < -180 or >180||y is < -90 or >90)return false;
        point=(y,x);
        return true;
    }

    private static double Metric(double lat1,double lon1,double lat2,double lon2)
    {
        var deg=Math.PI/180;
        var u=Math.Sin((lat2-lat1)*deg/2);
        var v=Math.Sin((lon2-lon1)*deg/2);
        var a=u*u+Math.Cos(lat1*deg)*Math.Cos(lat2*deg)*v*v;
        return 2*6371000*Math.Asin(Math.Sqrt(Math.Clamp(a,0,1)));
    }
}

