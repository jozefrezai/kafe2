using System.Text.Json;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public sealed record RankedSandboxIntegration(string Provider, int Priority, bool Enabled, int Revision,
    int TimeoutSeconds, IntegrationPublicOptions? Options);

/// <summary>Reads only known preview profiles; an explicit more-specific configuration never falls back to another scope.</summary>
public sealed class SandboxIntegrationRanker(KafeDbContext db, TimeProvider clock)
{
    public static string? Primary(IntegrationKind kind) => kind switch
    {
        IntegrationKind.Payment=>"mock-payment", IntegrationKind.Messaging=>"mock-messaging",
        IntegrationKind.Map=>"local-map", IntegrationKind.Routing=>"local-routing", _=>null
    };

    public async Task<IReadOnlyList<RankedSandboxIntegration>> ReadAsync(IntegrationKind kind, Guid branchId, CancellationToken ct=default)
    {
        if(Primary(kind) is not {} primary || branchId==Guid.Empty)return [];
        var city=await db.Branches.AsNoTracking().Where(b=>b.Id==branchId).Select(b=>(Guid?)b.CityId).SingleOrDefaultAsync(ct);
        if(city is null)return [];
        var now=clock.GetUtcNow();
        var candidates=new List<IntegrationRevision>();
        foreach(var provider in new[]{primary,primary+"-backup"})
        {
            var row=await db.Set<IntegrationRevision>().AsNoTracking()
                .Where(r=>r.Kind==kind&&r.ProviderKey==provider&&r.EnvironmentName=="Sandbox"&&r.EffectiveUtc<=now&&
                    (r.BranchId==branchId||r.BranchId==null&&(r.CityId==city||r.CityId==null)))
                .OrderByDescending(r=>r.BranchId!=null).ThenByDescending(r=>r.CityId!=null).ThenByDescending(r=>r.Revision)
                .FirstOrDefaultAsync(ct);
            if(row is not null)candidates.Add(row);
        }
        if(candidates.Count==0)return [];
        static int Scope(IntegrationRevision r)=>r.BranchId.HasValue?2:r.CityId.HasValue?1:0;
        var scope=candidates.Max(Scope);
        return candidates.Where(r=>Scope(r)==scope).OrderBy(r=>r.Priority).ThenBy(r=>r.ProviderKey,StringComparer.Ordinal)
            .Select(r=>Read(r,kind)).ToArray();
    }
    private static RankedSandboxIntegration Read(IntegrationRevision row,IntegrationKind kind)
    {
        var unusable=new RankedSandboxIntegration(row.ProviderKey,row.Priority,false,row.Revision,0,null);
        if(row.SecretReference is not null||row.Priority is <0 or >99)return unusable;
        try
        {
            using var json=JsonDocument.Parse(row.PublicSettingsJson);
            if(json.RootElement.ValueKind!=JsonValueKind.Object||!json.RootElement.TryGetProperty("TimeoutSeconds",out var timeout)||
                timeout.ValueKind!=JsonValueKind.Number||!timeout.TryGetInt32(out var seconds)||seconds is <1 or >45)return unusable;
            var options=json.RootElement.TryGetProperty("Options",out var supplied)?supplied.Deserialize<IntegrationPublicOptions>():null;
            return options is not null&&!options.IsValidFor(kind)?unusable:new(row.ProviderKey,row.Priority,row.Enabled,row.Revision,seconds,options);
        }
        catch(JsonException){return unusable;}
    }
}