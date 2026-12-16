using System.Data;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static partial class GrowthSandboxUi
{
    internal sealed record PreferencesInput(string Action,Guid? Area,int? Radius,TimeOnly? QuietFrom,TimeOnly? QuietUntil,int DailyLimit,bool Consent);
    internal static async Task<IResult> Preferences(KafeDbContext core,Guid customer,PreferencesInput input,CancellationToken ct)
    {
        if(input.Action is not ("list" or "save" or "clear"))return Results.BadRequest();
        await using var db=Open(core);
        if(!await db.FeatureActivations.AsNoTracking().AnyAsync(f=>f.Feature==GrowthFeature.ChannelNotifications&&f.Enabled,ct))
            return Results.Conflict();
        if(input.Action=="list")
        {
            var areas=await db.Set<LocalArea>().AsNoTracking().Where(a=>a.Enabled).OrderBy(a=>a.Name)
                .Select(x=>new {x.Id,x.Name,x.CityId}).Take(100).ToListAsync(ct);
            var own=await db.Set<CustomerGrowthPreferences>().AsNoTracking().Where(x=>x.CustomerId==customer)
                .Select(x=>new {x.SavedAreaId,x.RadiusMeters,x.QuietFrom,x.QuietUntil,x.TimeZoneId,x.DailyNoticeLimit}).SingleOrDefaultAsync(ct);
            return Results.Ok(new {preview=true,areas,own});
        }
        if(input.Action=="save"&&(!input.Consent||input.Area==Guid.Empty||input.Radius is <100 or >100000||
            input.Radius.HasValue&&!input.Area.HasValue||input.DailyLimit is <0 or >100||
            (input.QuietFrom.HasValue!=input.QuietUntil.HasValue)||
            input.QuietFrom.HasValue&&input.QuietFrom==input.QuietUntil))return Results.BadRequest();
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        var user=await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM dbo.AspNetUsers WITH (UPDLOCK,HOLDLOCK) WHERE Id={customer}
            """).SingleOrDefaultAsync(ct);
        if(user!=customer)return Results.Unauthorized();
        var prefs=db.Set<CustomerGrowthPreferences>();
        var current=await prefs.SingleOrDefaultAsync(x=>x.CustomerId==user,ct);
        if(input.Action=="clear")
        {
            if(current is not null){prefs.Remove(current);await db.SaveChangesAsync(ct);}
            await tx.CommitAsync(ct);return Results.Ok(new {preview=true,saved=false});
        }
        string? zone=input.QuietFrom.HasValue?"Asia/Tehran":null;
        if(input.Area is { } area)
        {
            var city=await db.Set<LocalArea>().AsNoTracking().Where(a=>a.Id==area&&a.Enabled)
                .Select(a=>a.CityId).SingleOrDefaultAsync(ct);
            if(city==Guid.Empty)return Results.NotFound();
            zone=await core.Cities.AsNoTracking().Where(c=>c.Id==city).Select(c=>c.TimeZoneId).SingleAsync(ct);
        }
        if(current is null){current=new CustomerGrowthPreferences {CustomerId=user};prefs.Add(current);}
        current.SavedAreaId=input.Area;current.RadiusMeters=input.Radius;current.QuietFrom=input.QuietFrom;
        current.QuietUntil=input.QuietUntil;current.TimeZoneId=zone;current.DailyNoticeLimit=input.DailyLimit;
        await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
        return Results.Ok(new {preview=true,saved=true});
    }
}

