using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static partial class GrowthSandboxUi
{
    internal sealed record MediaInput(string Action,Guid BranchId,Guid? Asset,int? Kind,string? Alt,int? DurationSeconds,bool? Approve,string? ImagePng,bool? UseSampleVideo=null);
    internal static async Task<IResult> Media(KafeDbContext core,Guid user,string role,MediaInput input,CancellationToken ct)
    {
        if(input.BranchId==Guid.Empty||input.Action is not ("list" or "draft" or "review"))return Results.BadRequest();
        var access=new BranchAccessReader(core);
        var owner=role=="Owner"&&await access.CanOwnerReadAsync(user,input.BranchId,ct);
        var moderator=role=="Manager"&&await ExactBranchPermission(core,user,input.BranchId,"Media.Review",ct);
        if(!owner&&!moderator)return Results.NotFound();
        if(input.Action=="draft"&&!owner||input.Action=="review"&&!moderator)return Results.StatusCode(403);
        await using var db=Open(core);
        if(!await db.FeatureActivations.AsNoTracking().AnyAsync(x=>x.Feature==GrowthFeature.DynamicProfiles&&x.Enabled,ct))
            return Results.Conflict();
        var assets=db.Set<BranchMediaAsset>();
        if(input.Action=="list")
        {
            var rows=await assets.AsNoTracking().Where(a=>a.BranchId==input.BranchId).OrderBy(a=>a.Position).ThenBy(a=>a.Id)
                .Select(x=>new {x.Id,x.Kind,x.Review,x.AlternativeText,x.DurationSeconds,x.Position}).Take(60).ToListAsync(ct);
            return Results.Ok(new{preview=true,items=rows,owner,moderator});
        }
        if(input.Action=="review")
        {
            if(input.Asset is not { } id||id==Guid.Empty||input.Approve is null)return Results.BadRequest();
            if(!await assets.AsNoTracking().AnyAsync(a=>a.Id==id&&a.BranchId==input.BranchId,ct))return Results.NotFound();
            var reviewed=await new SyntheticVenueMediaReviewWriter(db,TimeProvider.System).DecideAsync(user,id,input.Approve.Value,ct);
            return reviewed switch {
                SyntheticVenueMediaOutcome.Approved or SyntheticVenueMediaOutcome.Rejected or SyntheticVenueMediaOutcome.Replayed =>
                    Results.Ok(new {preview=true,status=reviewed.ToString()}),
                SyntheticVenueMediaOutcome.Missing or SyntheticVenueMediaOutcome.Forbidden=>Results.NotFound(),
                _=>Results.BadRequest()
            };
        }
        var alt=input.Alt?.Trim();
        if(input.Kind is not (1 or 2 or 3)||alt is null||alt.Length is <2 or >240||alt.Any(char.IsControl)||
            input.Kind==2&&input.DurationSeconds is not (>=1 and <=3600)||input.Kind!=2&&input.DurationSeconds is not null)
            return Results.BadRequest();
        // Built-in, silent fixture only: never accept a client URL, clip upload, or path.
        var sampleVideo=input.UseSampleVideo==true;
        if(sampleVideo&&(input.Kind!=2||input.DurationSeconds!=2||!string.IsNullOrEmpty(input.ImagePng)))
            return Results.BadRequest();
        var key=Guid.NewGuid();
        if(!string.IsNullOrEmpty(input.ImagePng)&&(input.Kind==2||
            !await StoreVenueTestImage(db,input.BranchId,key,input.ImagePng,ct)))return Results.BadRequest();
        var row=new BranchMediaAsset {Id=key,BranchId=input.BranchId,Kind=(VenueMediaKind)input.Kind.Value,
            Review=VenueMediaReview.Pending,AlternativeText=alt,Position=0,DurationSeconds=input.DurationSeconds,
            StorageKey=(sampleVideo?PreviewVideoPrefix:string.IsNullOrEmpty(input.ImagePng)?"preview-media:":PreviewImagePrefix)+key.ToString("N")};
        assets.Add(row);await db.SaveChangesAsync(ct);
        return Results.Ok(new {preview=true,id=row.Id,status="Pending"});
    }
}

