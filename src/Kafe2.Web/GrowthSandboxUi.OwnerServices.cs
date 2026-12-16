using System.Data;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static partial class GrowthSandboxUi
{
    internal sealed record OwnerServiceInput(Guid? Id,string? Name,long? PriceRial,int? LeadMinutes,int? Capacity,int? ExpectedRevision,bool? Enabled);
    private static async Task<IResult> OwnerServices(KafeDbContext core,Guid user,Guid branchId,string action,OwnerServiceInput? input,CancellationToken ct)
    {
        await using var db=Open(core);
        if(!await db.FeatureActivations.AsNoTracking().AnyAsync(x=>x.Feature==GrowthFeature.OptionalServices&&x.Enabled,ct))
            return Results.Conflict(new {reason="Disabled"});
        var clock=SandboxElapsedClock.Instance;
        var now=clock.GetUtcNow();
        var services=db.Set<OptionalVenueService>();
        var terms=db.Set<OptionalServiceTerms>();
        if(action=="service-list")
        {
            var rows=await (from s in services.AsNoTracking()
                join t in terms.AsNoTracking() on s.Id equals t.ServiceId
                where s.BranchId==branchId&&t.EffectiveUntilUtc==null
                orderby s.Name,s.Id
                select new{s.Id,s.Name,s.Enabled,t.PriceRial,t.MinimumLeadMinutes,t.CapacityPerWindow,t.Revision})
                .Take(60).ToListAsync(ct);
            return Results.Ok(new{preview=true,items=rows});
        }
        if(input?.Id is not {} id||id==Guid.Empty)return Results.BadRequest();
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        // Same per-service update lock used by checkout, so edited terms cannot replace the terms in a frozen selection.
        var existingId=await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM v2.OptionalVenueServices WITH(UPDLOCK,HOLDLOCK) WHERE Id={id}
            """).SingleOrDefaultAsync(ct);
        var existing=existingId==id?await services.SingleAsync(x=>x.Id==id,ct):null;
        if(existing is not null&&existing.BranchId!=branchId)return Results.NotFound();
        if(action=="service-toggle")
        {
            if(existing is null)return Results.NotFound();
            if(input.Enabled is not {} on)return Results.BadRequest();
            existing.Enabled=on;await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
            return Results.Ok(new{preview=true,id,enabled=on});
        }
        var name=input.Name?.Trim();
        if(name is null||name.Length is <2 or >100||name.Any(char.IsControl)||
            input.PriceRial is not (>=0 and <=100_000_000)||input.LeadMinutes is not (>=0 and <=10080)||
            input.Capacity is not (>=1 and <=100))return Results.BadRequest();
        OptionalServiceTerms Next(int rev)=>new(){Id=Guid.NewGuid(),ServiceId=id,Revision=rev,
            PriceRial=input.PriceRial.Value,MinimumLeadMinutes=input.LeadMinutes.Value,CapacityPerWindow=input.Capacity.Value,EffectiveFromUtc=now};
        if(action=="service-create")
        {
            if(existing is not null)
            {
                var old=await terms.AsNoTracking().SingleOrDefaultAsync(x=>x.ServiceId==id&&x.Revision==1,ct);
                if(existing.Name!=name||old is null||old.PriceRial!=input.PriceRial||old.MinimumLeadMinutes!=input.LeadMinutes||
                    old.CapacityPerWindow!=input.Capacity)return Results.Conflict(new{reason="RequestChanged"});
                return Results.Ok(new{preview=true,id,replayed=true,revision=1});
            }
            if(await services.CountAsync(x=>x.BranchId==branchId,ct)>=60)return Results.Conflict(new{reason="Limit"});
            services.Add(new(){Id=id,BranchId=branchId,Code="preview-"+id.ToString("N"),Name=name,Enabled=false});
            terms.Add(Next(1));
            await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
            return Results.Ok(new{preview=true,id,enabled=false,revision=1});
        }
        if(existing is null)return Results.NotFound();
        var current=await terms.SingleOrDefaultAsync(x=>x.ServiceId==id&&x.EffectiveUntilUtc==null,ct);
        if(current is null||current.Revision!=input.ExpectedRevision||now<=current.EffectiveFromUtc||current.Revision==int.MaxValue)
            return Results.Conflict(new{reason="TermsChanged"});
        current.EffectiveUntilUtc=now;
        await db.SaveChangesAsync(ct); // Close the filtered unique key before inserting the new open terms.
        existing.Name=name;
        terms.Add(Next(current.Revision+1));
        await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
        return Results.Ok(new{preview=true,id,revision=current.Revision+1});
    }
}