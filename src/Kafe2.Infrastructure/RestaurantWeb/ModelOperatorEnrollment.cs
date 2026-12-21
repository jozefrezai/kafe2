using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

internal sealed record ModelEnrollmentReceipt(DateTimeOffset ConfirmedUtc, DateTimeOffset ValidUntilUtc, string Signature);
internal sealed record ModelEnrollmentState(Guid Id,int Revision,byte State,RestaurantModelRouteDraft Draft,
    string Prompt,Guid LocatorId,string? Envelope);

internal sealed class ModelOperatorEnrollment(KafeRestaurantWebDbContext db,RestaurantModelCredentialVault vault,
    RSA trustedVerifier,TimeProvider clock)
{
    internal static string Digest(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    internal Task<ModelEnrollmentState?> ReadAsync(Guid branch,RestaurantModelPurpose purpose,RestaurantModelProvider provider,
        CancellationToken ct=default)=>Load(branch,purpose,provider,ct);

    private async Task<ModelEnrollmentState?> Load(Guid branch,RestaurantModelPurpose purpose,RestaurantModelProvider provider,CancellationToken ct)
    {
        var rows=await db.Database.SqlQuery<Row>($"""
            SELECT TOP(1) Id,Revision,State,BranchId,Purpose,Provider,Model,PromptRevisionId,Prompt,
                CloudflareAccount,Priority,DailyUnits,DailyRial,MonthlyRial,PerCallRial,SlotId,LocatorId,Envelope
            FROM v3.OperationalModelRoutes WITH(UPDLOCK,HOLDLOCK)
            WHERE BranchId={branch} AND Purpose={(byte)purpose} AND Provider={(byte)provider} ORDER BY Revision DESC
            """).ToListAsync(ct);
        var r=rows.SingleOrDefault();
        return r is null?null:new(r.Id,r.Revision,r.State,new(r.BranchId,(RestaurantModelPurpose)r.Purpose,
            (RestaurantModelProvider)r.Provider,r.Model,r.PromptRevisionId,r.SlotId,r.CloudflareAccount,r.Priority,
            r.DailyUnits,r.DailyRial,r.MonthlyRial,r.PerCallRial),r.Prompt,r.LocatorId,r.Envelope);
    }

    internal async Task<Guid?> StageAsync(RestaurantModelRouteDraft draft,int expected,string prompt,byte[] token,
        CancellationToken ct=default)
    {
        if(draft.Provider==RestaurantModelProvider.LocalOllama || RestaurantModelRoutingCatalog.Plan(draft) is null ||
            !RestaurantModelRequestRehearsal.ValidText(prompt,4096) || expected is <0 or int.MaxValue) return null;
        var id=Guid.NewGuid();
        var locator=Guid.NewGuid();
        var slot=new ModelVaultSlot(draft.ProtectedSecretSlotId!.Value,locator,1,null);
        var wrapped=vault.Seal(new(id,draft,false,Digest(prompt)),slot,token);
        if(wrapped is not {Length:>0 and <=4096}) return null;
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        var old=await Load(draft.BranchId,draft.Purpose,draft.Provider,ct);
        if((old?.Revision??0)!=expected ||
            !(await db.Database.SqlQuery<int>($"""
              SELECT COUNT(*) AS [Value] FROM dbo.Branches b JOIN dbo.Businesses z ON z.Id=b.BusinessId
              WHERE b.Id={draft.BranchId} AND z.Type=2
              """).ToListAsync(ct)).Single().Equals(1)) return null;
        await Insert(new(id,expected+1,1,draft,prompt,locator,wrapped),null,null,ct);
        await tx.CommitAsync(ct);
        return id;
    }

    internal static byte[]? Challenge(ModelEnrollmentState state,DateTimeOffset issued,DateTimeOffset validUntil)
    {
        if(state.State!=1 || state.Envelope is null || issued.Offset!=TimeSpan.Zero || validUntil.Offset!=TimeSpan.Zero ||
            validUntil<=issued || validUntil-issued>TimeSpan.FromDays(7)) return null;
        return JsonSerializer.SerializeToUtf8Bytes(new {
            version="kafe2-model-verification-v1", id=state.Id, revision=state.Revision,
            route=state.Draft, locator=state.LocatorId, prompt=Digest(state.Prompt),
            credential=Digest(state.Envelope), confirmed=issued, expires=validUntil
        });
    }

    internal async Task<Guid?> ApproveAsync(Guid branch,RestaurantModelPurpose purpose,RestaurantModelProvider provider,
        Guid expected,ModelEnrollmentReceipt receipt,CancellationToken ct=default)
    {
        var now=clock.GetUtcNow();
        if(receipt.ConfirmedUtc>now || receipt.ValidUntilUtc<=now || trustedVerifier.KeySize<2048 ||
            receipt.Signature is not {Length:>0 and <=2048}) return null;
        byte[] sig;
        try { sig=Convert.FromBase64String(receipt.Signature); } catch(FormatException) { return null; }
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        var old=await Load(branch,purpose,provider,ct);
        if(old is null || old.Id!=expected || old.Revision==int.MaxValue ||
            Challenge(old,receipt.ConfirmedUtc,receipt.ValidUntilUtc) is not { } challenge ||
            !trustedVerifier.VerifyData(challenge,sig,HashAlgorithmName.SHA256,RSASignaturePadding.Pss)) return null;
        var newId=Guid.NewGuid();
        var slot=new ModelVaultSlot(old.Draft.ProtectedSecretSlotId!.Value,old.LocatorId,1,null);
        var promptHash=Digest(old.Prompt);
        var wrapped=vault.RebindAfterApproval(new(old.Id,old.Draft,false,promptHash),
            new(newId,old.Draft,false,promptHash),slot,old.Envelope!);
        if(wrapped is not {Length:>0 and <=4096}) return null;
        await Insert(old with {Id=newId,Revision=old.Revision+1,State=2,Envelope=wrapped},
            receipt.ConfirmedUtc,receipt.ValidUntilUtc,ct);
        await tx.CommitAsync(ct);
        return newId;
    }

    private Task Insert(ModelEnrollmentState s,DateTimeOffset? verified,DateTimeOffset? valid,CancellationToken ct)
    {
        var d=s.Draft;
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT v3.OperationalModelRoutes(Id,BranchId,Purpose,Provider,Revision,State,Model,PromptRevisionId,Prompt,
                CloudflareAccount,Priority,DailyUnits,DailyRial,MonthlyRial,PerCallRial,SlotId,LocatorId,Envelope,
                VerifiedUtc,ValidUntilUtc,PromptSha256,EnvelopeSha256)
            VALUES({s.Id},{d.BranchId},{(byte)d.Purpose},{(byte)d.Provider},{s.Revision},{s.State},{d.Model},
                {d.PromptRevisionId},{s.Prompt},{d.CloudflareAccount},{d.Priority},{d.DailyUnits},{d.DailyRial},
                {d.MonthlyRial},{d.PerCallRial},{d.ProtectedSecretSlotId},{s.LocatorId},{s.Envelope},{verified},{valid},
                {(verified.HasValue?Digest(s.Prompt):null)},{(verified.HasValue?Digest(s.Envelope!):null)})
            """,ct);
    }

    private sealed record Row(Guid Id,int Revision,byte State,Guid BranchId,byte Purpose,byte Provider,string Model,
        Guid PromptRevisionId,string Prompt,string? CloudflareAccount,byte Priority,long DailyUnits,long DailyRial,
        long MonthlyRial,long PerCallRial,Guid SlotId,Guid LocatorId,string? Envelope);
}
