using System.Security.Cryptography;
using System.Text;

namespace Kafe2.Infrastructure.RestaurantWeb;

internal enum OperationalRouteState { Disabled, PendingVerification, Enabled, Retired }
internal sealed record OperationalRouteRevision(Guid Id, RestaurantModelRouteDraft Draft,
    OperationalRouteState State, string Prompt, ModelVaultSlot? Slot=null, string? Envelope=null);
// Created only by a trusted verification store. A rehearsal must never populate this collection.
internal sealed record OperationalConnectionReceipt(Guid RevisionId, RestaurantModelRouteDraft VerifiedDraft,
    string PromptSha256, ModelVaultSlot Slot, string EnvelopeSha256, DateTimeOffset ConfirmedUtc,
    DateTimeOffset ValidUntilUtc, bool Revoked=false);

internal static class RestaurantOperationalRouteResolver
{
    internal static IReadOnlyList<OperationalDispatchSettings> Resolve(Guid branch, RestaurantModelPurpose purpose,
        IReadOnlyCollection<OperationalRouteRevision> current,
        IReadOnlyCollection<OperationalConnectionReceipt> receipts,
        DateTimeOffset now, bool preferNoProviderCharge, bool permitPaid)
    {
        if(branch==Guid.Empty || !Enum.IsDefined(purpose) || current.Count>60 || receipts.Count>60) return [];
        var scoped=current.Where(x=>x.Draft.BranchId==branch && x.Draft.Purpose==purpose).ToArray();
        // Ambiguous current state must not fall through to an older or losing revision.
        if(scoped.Select(x=>x.Draft.Provider).Distinct().Count()!=scoped.Length ||
            scoped.Select(x=>x.Id).Distinct().Count()!=scoped.Length) return [];
        var eligible=new Dictionary<RestaurantModelProvider,OperationalDispatchSettings>();
        foreach(var revision in scoped)
        {
            var d=revision.Draft;
            if(revision.Id==Guid.Empty || revision.State!=OperationalRouteState.Enabled ||
                d.Provider==RestaurantModelProvider.LocalOllama || RestaurantModelRoutingCatalog.Plan(d) is null ||
                !RestaurantModelRequestRehearsal.ValidText(revision.Prompt,4096) ||
                revision.Slot is not { } slot || d.ProtectedSecretSlotId!=slot.Id || slot.RetiredUtc is not null ||
                slot.LocatorId==Guid.Empty || slot.Kind!=RestaurantModelCredentialVault.ProtectedEnvelopeKind ||
                revision.Envelope is not {Length:>0 and <=4096} envelope) continue;
            var matching=receipts.Where(x=>x.RevisionId==revision.Id).Take(2).ToArray();
            if(matching.Length!=1) continue;
            var receipt=matching[0];
            var promptHash=Digest(revision.Prompt);
            if(receipt.Revoked || receipt.VerifiedDraft!=d || receipt.Slot!=slot ||
                receipt.ConfirmedUtc>now || receipt.ValidUntilUtc<=now ||
                !promptHash.Equals(receipt.PromptSha256,StringComparison.OrdinalIgnoreCase) ||
                !Digest(envelope).Equals(receipt.EnvelopeSha256,StringComparison.OrdinalIgnoreCase)) continue;
            eligible.Add(d.Provider,new(new(revision.Id,d,true,promptHash),revision.Prompt,slot,envelope));
        }
        return RestaurantModelRoutingCatalog.Select(branch,purpose,
            eligible.Values.Select(x=>x.Verification.Draft).ToArray(),preferNoProviderCharge,permitPaid)
            .Select(x=>eligible[x.Draft.Provider]).ToArray();
    }

    private static string Digest(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
