using System.Data;
using System.Security.Cryptography;
using Kafe2.Application.Auth;
using Kafe2.Domain.Trading;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum PendingOwnerPhoneOutcome { Invalid, Unauthorized, Unavailable, Throttled, DeliveryNotConfirmed,
    ChallengeIssued, PhoneVerified, AlreadyVerified }
public sealed record PendingOwnerPhoneResult(PendingOwnerPhoneOutcome Outcome,Guid? ChallengeId=null);

/// <summary>Bind verified contact phone to the exact provisional account created by the marketer.
/// Access is only the restricted pending invitation; owner full login, MFA, approval and public visibility
/// remain separate. This service is internal to the unexposed verified-enrollment workflow.</summary>
public sealed class PendingOwnerPhoneWriter(KafeDbContext db, TimeProvider clock, CustomerOtpCodes codes)
{
    private sealed record Draft(Guid BranchId,Guid OwnerId,string ContactPhone,string? PhoneNumber,bool PhoneNumberConfirmed)
    { public override string ToString()=>nameof(Draft); }
    private static bool ValidToken(string? token)=>token is {Length:64}&&token.All(char.IsAsciiHexDigit);
    private static byte[] Digest(string token)=>SHA256.HashData(Convert.FromHexString(token));

    internal static string? CanonicalContact(string? phone)
    {
        if(string.IsNullOrWhiteSpace(phone))return null;
        var value=phone.Trim();
        if(value is {Length:11}&&value.StartsWith("09",StringComparison.Ordinal)&&value.All(char.IsAsciiDigit))
            value="+98"+value[1..];
        if(value.Length is <10 or >16||value[0]!='+'||value[1] is <'1' or >'9'||!value[2..].All(char.IsAsciiDigit))return null;
        return value;
    }

    public async Task<PendingOwnerPhoneResult> IssueAsync(string? invitationBearer,string? phone,CancellationToken ct=default)
    {
        if(!ValidToken(invitationBearer))return new(PendingOwnerPhoneOutcome.Unauthorized);
        var canonical=CanonicalContact(phone);
        if(canonical is null)return new(PendingOwnerPhoneOutcome.Invalid);
        EnsureFresh();
        var draft=await Read(Digest(invitationBearer!),ct);
        if(draft is null)return new(PendingOwnerPhoneOutcome.Unauthorized);
        if(CanonicalContact(draft.ContactPhone)!=canonical)return new(PendingOwnerPhoneOutcome.Invalid);
        if(draft.PhoneNumberConfirmed&&draft.PhoneNumber!=canonical)
            return new(PendingOwnerPhoneOutcome.Unavailable);
        if(await OtherOrganizationUsesPhone(draft.OwnerId,canonical,ct))
            return new(PendingOwnerPhoneOutcome.Unavailable);
        var issue=await codes.IssueForOwnerEnrollmentAsync(draft.BranchId,canonical,ct);
        return issue.Outcome switch
        {
            CustomerCodeSendOutcome.Sent when issue.ChallengeId is Guid id=>new(PendingOwnerPhoneOutcome.ChallengeIssued,id),
            CustomerCodeSendOutcome.Throttled=>new(PendingOwnerPhoneOutcome.Throttled),
            CustomerCodeSendOutcome.DeliveryNotConfirmed=>new(PendingOwnerPhoneOutcome.DeliveryNotConfirmed),
            _=>new(PendingOwnerPhoneOutcome.Invalid)
        };
    }

    public async Task<PendingOwnerPhoneResult> VerifyAsync(string? invitationBearer,string? phone,Guid challenge,
        string? otp,CancellationToken ct=default)
    {
        if(!ValidToken(invitationBearer))return new(PendingOwnerPhoneOutcome.Unauthorized);
        var canonical=CanonicalContact(phone);
        if(canonical is null||challenge==Guid.Empty||otp is not {Length:6}||!otp.All(char.IsAsciiDigit))
            return new(PendingOwnerPhoneOutcome.Invalid);
        EnsureFresh();
        var digest=Digest(invitationBearer!);
        var draft=await Read(digest,ct);
        if(draft is null)return new(PendingOwnerPhoneOutcome.Unauthorized);
        if(CanonicalContact(draft.ContactPhone)!=canonical)return new(PendingOwnerPhoneOutcome.Invalid);
        if(draft.PhoneNumberConfirmed&&draft.PhoneNumber!=canonical)
            return new(PendingOwnerPhoneOutcome.Unavailable);
        var proof=await codes.VerifyForOwnerEnrollmentAsync(draft.BranchId,challenge,canonical,otp,ct);
        if(proof.Outcome!=CustomerCodeVerifyOutcome.Verified||proof.Mobile!=canonical)
            return new(PendingOwnerPhoneOutcome.Invalid);

        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        if(!await BookingAllocation.Lock(db,"AspNetUsers",draft.OwnerId,ct))
            return new(PendingOwnerPhoneOutcome.Unavailable);
        // Re-read the same invitation under the write lock; a logout, change of
        // contact data or expired session may have occurred after OTP consumption.
        var current=await Read(digest,ct);
        if(current is null||current.OwnerId!=draft.OwnerId||current.BranchId!=draft.BranchId||
            CanonicalContact(current.ContactPhone)!=canonical)
            return new(PendingOwnerPhoneOutcome.Unauthorized);
        if(current.PhoneNumberConfirmed&&current.PhoneNumber!=canonical)
            return new(PendingOwnerPhoneOutcome.Unavailable);
        if(await OtherOrganizationUsesPhone(current.OwnerId,canonical,ct))
            return new(PendingOwnerPhoneOutcome.Unavailable);
        var owner=await db.Users.SingleAsync(u=>u.Id==current.OwnerId,ct);
        var now=clock.GetUtcNow();var already=owner.PhoneNumberConfirmed;
        owner.PhoneNumber=canonical;owner.PhoneNumberConfirmed=true;
        // Never set UserName, PasswordHash, organization role, MFA or branch approval here.
        owner.SecurityStamp=Guid.NewGuid().ToString("N");owner.ConcurrencyStamp=Guid.NewGuid().ToString("N");
        db.Add(new AuditRecord{Id=Guid.NewGuid(),ActorId=owner.Id,BranchId=current.BranchId,TargetId=owner.Id,
            TargetKind="PendingOwner",Action=already?"PendingOwnerPhoneReverified":"PendingOwnerPhoneVerified",
            CorrelationId=challenge,RecordedUtc=now});
        await db.SaveChangesAsync(ct);
        // Same active invitation session + exact owner/branch + one consumed OTP.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.PendingOwnerPhoneProofs(ChallengeId,BranchId,OwnerId,InvitationSessionDigest,VerifiedUtc)
            VALUES({challenge},{current.BranchId},{owner.Id},{digest},{now})
            """,ct);
        await tx.CommitAsync(ct);
        return new(PendingOwnerPhoneOutcome.PhoneVerified);
    }

    private Task<Draft?> Read(byte[] digest,CancellationToken ct)=>
        db.Database.SqlQuery<Draft>($"""
            SELECT b.Id BranchId,z.OwnerId,e.ContactPhone,u.PhoneNumber,u.PhoneNumberConfirmed
            FROM dbo.CafeOwnerEnrollmentDrafts e WITH(UPDLOCK,HOLDLOCK)
            JOIN dbo.Branches b ON b.Id=e.BranchId
            JOIN dbo.Businesses z ON z.Id=b.BusinessId
            JOIN dbo.AspNetUsers u ON u.Id=z.OwnerId
            WHERE e.SessionDigest={digest} AND e.SessionExpiresUtc>{clock.GetUtcNow()}
              AND e.PasswordChangedUtc IS NOT NULL AND e.ProfileSavedUtc IS NOT NULL AND e.ContactPhone IS NOT NULL
              AND b.OwnerAcceptance=0 AND z.Type=1 AND z.RecruitedById=e.IssuedById
              AND u.UserName IS NULL AND u.NormalizedUserName IS NULL AND u.PasswordHash IS NULL AND u.TwoFactorEnabled=0
              AND NOT EXISTS(SELECT 1 FROM dbo.OrganizationMfa m WHERE m.UserId=u.Id)
              AND NOT EXISTS(SELECT 1 FROM dbo.AspNetUserRoles r WHERE r.UserId=u.Id)
              AND NOT EXISTS(SELECT 1 FROM dbo.ScopedRoleAssignments a WHERE a.UserId=u.Id)
              AND EXISTS(SELECT 1 FROM dbo.AuditRecords a WHERE a.ActorId=e.IssuedById AND a.BranchId=b.Id
                   AND a.TargetId=b.Id AND a.TargetKind='Branch' AND a.Action='PendingOwnerRegistered')
            """).SingleOrDefaultAsync(ct);

    // Keep an existing customer intact; do not silently merge or promote it.
    // Existing organization owners/staff must follow their authorized account-linking workflow.
    private Task<bool> OtherOrganizationUsesPhone(Guid owner,string canonical,CancellationToken ct)=>
        db.Users.AnyAsync(u=>u.Id!=owner&&u.PhoneNumberConfirmed&&u.PhoneNumber==canonical&&
            (db.Businesses.Any(b=>b.OwnerId==u.Id||b.RecruitedById==u.Id)||
             db.Set<ScopedRoleAssignment>().Any(a=>a.UserId==u.Id)||
             db.Set<IdentityUserRole<Guid>>().Any(r=>r.UserId==u.Id)),ct);
    private void EnsureFresh()
    {
        if(db.Database.CurrentTransaction is not null||db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh pending owner verification context.");
    }
}
