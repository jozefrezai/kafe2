using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

// No public writer: production enrollment/verification must use a separate trusted privilege.
// A failed verification or a retired revision is current, never a request to reuse the older revision.
internal sealed class RestaurantOperationalRouteStore(KafeRestaurantWebDbContext db,TimeProvider clock)
{
    internal async Task<IReadOnlyList<OperationalDispatchSettings>> ResolveAsync(Guid branch,RestaurantModelPurpose purpose,
        bool preferNoProviderCharge,bool permitPaid,CancellationToken ct=default)
    {
        if(branch==Guid.Empty || !Enum.IsDefined(purpose)) return [];
        var rows=await db.Database.SqlQuery<Row>($"""
            SELECT Id,BranchId,Purpose,Provider,State,Model,PromptRevisionId,Prompt,CloudflareAccount,
                Priority,DailyUnits,DailyRial,MonthlyRial,PerCallRial,SlotId,LocatorId,Envelope,
                VerifiedUtc,ValidUntilUtc,PromptSha256,EnvelopeSha256
            FROM (
                SELECT *,ROW_NUMBER() OVER(PARTITION BY Provider ORDER BY Revision DESC) AS Position
                FROM v3.OperationalModelRoutes WHERE BranchId={branch} AND Purpose={(byte)purpose}
            ) AS Latest WHERE Position=1
            """).ToListAsync(ct);
        var revisions=new List<OperationalRouteRevision>(rows.Count);
        var receipts=new List<OperationalConnectionReceipt>(rows.Count);
        foreach(var row in rows)
        {
            var draft=new RestaurantModelRouteDraft(row.BranchId,(RestaurantModelPurpose)row.Purpose,
                (RestaurantModelProvider)row.Provider,row.Model,row.PromptRevisionId,row.SlotId,row.CloudflareAccount,
                row.Priority,row.DailyUnits,row.DailyRial,row.MonthlyRial,row.PerCallRial);
            var slot=new ModelVaultSlot(row.SlotId,row.LocatorId,RestaurantModelCredentialVault.ProtectedEnvelopeKind,null);
            revisions.Add(new(row.Id,draft,(OperationalRouteState)row.State,row.Prompt,slot,row.Envelope));
            if(row.VerifiedUtc is { } verified && row.ValidUntilUtc is { } valid &&
                row.PromptSha256 is { } prompt && row.EnvelopeSha256 is { } envelope)
                receipts.Add(new(row.Id,draft,prompt,slot,envelope,verified,valid));
        }
        return RestaurantOperationalRouteResolver.Resolve(branch,purpose,revisions,receipts,clock.GetUtcNow(),
            preferNoProviderCharge,permitPaid);
    }

    private sealed record Row(Guid Id,Guid BranchId,byte Purpose,byte Provider,byte State,string Model,
        Guid PromptRevisionId,string Prompt,string? CloudflareAccount,byte Priority,long DailyUnits,long DailyRial,
        long MonthlyRial,long PerCallRial,Guid SlotId,Guid LocatorId,string? Envelope,DateTimeOffset? VerifiedUtc,
        DateTimeOffset? ValidUntilUtc,string? PromptSha256,string? EnvelopeSha256);
}
