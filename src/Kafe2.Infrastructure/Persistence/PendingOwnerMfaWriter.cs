using System.Data;
using System.Security.Cryptography;
using System.Text;
using Kafe2.Domain.Trading;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum PendingOwnerMfaOutcome { Invalid, Unauthorized, Unavailable, Throttled, Expired, Begun, Verified }
public sealed record PendingOwnerMfaResult(PendingOwnerMfaOutcome Outcome,Guid? EnrollmentId=null,string? PairingKey=null)
{ public override string ToString()=>nameof(PendingOwnerMfaResult); }

/// <summary>Finish an initial invited owner's independent identity. All entrypoints remain internal
/// to the gated onboarding workflow until actual SQL acceptance is proven.</summary>
public sealed class PendingOwnerMfaWriter(KafeDbContext db,TimeProvider clock,IDataProtectionProvider protection,
    IPasswordHasher<KafeUser> passwordHasher)
{
    private sealed record Draft(Guid BranchId,Guid OwnerId,string NormalizedLogin,string PasswordVerifier,string ContactPhone,string PhoneNumber)
    {public override string ToString()=>nameof(Draft);}
    private sealed record Enrollment(Guid EnrollmentId,byte[] ProtectedSecret,DateTimeOffset ExpiresUtc,int AttemptsRemaining,DateTimeOffset? ConsumedUtc)
    {public override string ToString()=>nameof(Enrollment);}
    private static readonly PasswordHasher<KafeUser> InviteHasher=new();
    private static readonly KafeUser Subject=new();
    private static bool ValidToken(string? token)=>token is {Length:64}&&token.All(char.IsAsciiHexDigit);
    private static byte[] Digest(string token)=>SHA256.HashData(Convert.FromHexString(token));

    public async Task<PendingOwnerMfaResult> BeginAsync(string? invitationBearer,Guid phoneChallenge,CancellationToken ct=default)
    {
        if(!ValidToken(invitationBearer))return new(PendingOwnerMfaOutcome.Unauthorized);
        if(phoneChallenge==Guid.Empty)return new(PendingOwnerMfaOutcome.Invalid);
        EnsureFresh();
        var digest=Digest(invitationBearer!);
        var before=await Read(digest,ct);
        if(before is null)return new(PendingOwnerMfaOutcome.Unauthorized);
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        if(!await BookingAllocation.Lock(db,"AspNetUsers",before.OwnerId,ct))return new(PendingOwnerMfaOutcome.Unavailable);
        var current=await Read(digest,ct);
        if(!Same(before,current))return new(PendingOwnerMfaOutcome.Unauthorized);
        var owner=before.OwnerId;var branch=before.BranchId;var now=clock.GetUtcNow();
        var eligible=await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM dbo.PendingOwnerPhoneProofs WITH(UPDLOCK,HOLDLOCK)
            WHERE ChallengeId={phoneChallenge} AND OwnerId={owner} AND BranchId={branch}
              AND InvitationSessionDigest={digest} AND VerifiedUtc>{now.AddMinutes(-5)} AND VerifiedUtc<={now}
              AND PairingEnrollmentId IS NULL AND PairedUtc IS NULL
            """).SingleAsync(ct);
        if(eligible!=1)return new(PendingOwnerMfaOutcome.Unavailable);
        var prior=await ReadEnrollment(owner,ct);
        if(prior is not null&&prior.ExpiresUtc>now)return new(PendingOwnerMfaOutcome.Throttled);
        var id=Guid.NewGuid();var secret=RandomNumberGenerator.GetBytes(20);
        try{
            var saved=OrganizationSessions.ProtectProvisionedSecret(protection,owner,secret);
            if(prior is not null)
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    DELETE dbo.OrganizationEnrollment WHERE UserId={owner} AND ExpiresUtc<={now}
                    """,ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.OrganizationEnrollment(UserId,EnrollmentId,ProtectedSecret,IssuedUtc,ExpiresUtc,AttemptsRemaining)
                VALUES({owner},{id},{saved},{now},{now.AddMinutes(10)},5)
                """,ct);
            var linked=await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.PendingOwnerPhoneProofs SET PairingEnrollmentId={id},PairedUtc={now}
                WHERE ChallengeId={phoneChallenge} AND OwnerId={owner} AND BranchId={branch}
                  AND InvitationSessionDigest={digest} AND PairingEnrollmentId IS NULL AND PairedUtc IS NULL
                """,ct);
            if(linked!=1)return new(PendingOwnerMfaOutcome.Unavailable);
            await tx.CommitAsync(ct);
            return new(PendingOwnerMfaOutcome.Begun,id,Base32(secret));
        }finally{CryptographicOperations.ZeroMemory(secret);}
    }

    public async Task<PendingOwnerMfaResult> CompleteAsync(string? invitationBearer,Guid enrollmentId,string? login,
        string? password,string? otp,bool acceptOwner,CancellationToken ct=default)
    {
        if(!ValidToken(invitationBearer))return new(PendingOwnerMfaOutcome.Unauthorized);
        var normalized=CafeOwnerEnrollmentCredentials.NormalizeLogin(login);
        if(!acceptOwner||enrollmentId==Guid.Empty||normalized is null||!CafeOwnerEnrollmentCredentials.ValidSecret(password)||
            otp is not {Length:6}||!otp.All(char.IsAsciiDigit))
            return new(PendingOwnerMfaOutcome.Invalid);
        EnsureFresh();
        var digest=Digest(invitationBearer!);
        var before=await Read(digest,ct);
        if(before is null)return new(PendingOwnerMfaOutcome.Unauthorized);
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        if(!await OrganizationUsernameNamespace.TryAcquireAsync(db,ct))return new(PendingOwnerMfaOutcome.Unavailable);
        if(!await BookingAllocation.Lock(db,"AspNetUsers",before.OwnerId,ct))return new(PendingOwnerMfaOutcome.Unavailable);
        var current=await Read(digest,ct);
        if(!Same(before,current))return new(PendingOwnerMfaOutcome.Unauthorized);
        var ownerId=before.OwnerId;var branchId=before.BranchId;var now=clock.GetUtcNow();
        var linked=await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM dbo.PendingOwnerPhoneProofs WITH(UPDLOCK,HOLDLOCK)
            WHERE PairingEnrollmentId={enrollmentId} AND OwnerId={ownerId} AND BranchId={branchId}
              AND InvitationSessionDigest={digest} AND PairedUtc IS NOT NULL AND PairedUtc<={now}
            """).SingleAsync(ct);
        var pending=await ReadEnrollment(ownerId,ct);
        if(linked!=1||pending is null||pending.EnrollmentId!=enrollmentId)return new(PendingOwnerMfaOutcome.Unauthorized);
        if(pending.ExpiresUtc<=now||pending.ConsumedUtc is not null||pending.AttemptsRemaining<=0)
            return new(PendingOwnerMfaOutcome.Expired);
        long counter=-1;
        if(normalized==before.NormalizedLogin&&InviteHasher.VerifyHashedPassword(Subject,before.PasswordVerifier,password!)!=PasswordVerificationResult.Failed)
        {
            byte[] raw;
            try{raw=protection.CreateProtector("KAFE2","organization-totp","v1",ownerId.ToString("N")).Unprotect(pending.ProtectedSecret);}
            catch(CryptographicException){return new(PendingOwnerMfaOutcome.Unavailable);}
            try{counter=OrganizationSessions.VerifyCounter(raw,otp,now,-1);}
            finally{CryptographicOperations.ZeroMemory(raw);}
        }
        if(counter<0){
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.OrganizationEnrollment SET AttemptsRemaining=AttemptsRemaining-1
                WHERE UserId={ownerId} AND EnrollmentId={enrollmentId} AND AttemptsRemaining>0
                """,ct);
            await tx.CommitAsync(ct);
            return new(PendingOwnerMfaOutcome.Invalid);
        }
        if(await OrganizationUsernameNamespace.IsTakenAsync(db,normalized,ownerId,branchId,ct))
            return new(PendingOwnerMfaOutcome.Unavailable);
        var account=await db.Users.SingleAsync(u=>u.Id==ownerId,ct);
        var branch=await db.Branches.SingleAsync(b=>b.Id==branchId,ct);
        if(branch.OwnerAcceptance!=ReviewState.Pending)return new(PendingOwnerMfaOutcome.Unavailable);
        account.UserName=login;account.NormalizedUserName=normalized;
        account.PasswordHash=passwordHasher.HashPassword(account,password!);
        account.TwoFactorEnabled=true;account.SecurityStamp=Guid.NewGuid().ToString("N");
        account.ConcurrencyStamp=Guid.NewGuid().ToString("N");
        branch.OwnerAcceptance=ReviewState.Accepted;
        // Exact explicit owner consent, no business/map publication or payment privilege here.
        db.Add(new AuditRecord{Id=Guid.NewGuid(),ActorId=ownerId,BranchId=branchId,TargetId=branchId,TargetKind="Branch",
            CorrelationId=enrollmentId,Action="AcceptAsOwner",RecordedUtc=now});
        db.Add(new AuditRecord{Id=Guid.NewGuid(),ActorId=ownerId,BranchId=branchId,TargetId=ownerId,TargetKind="PendingOwner",
            CorrelationId=enrollmentId,Action="PendingOwnerMfaCompleted",RecordedUtc=now});
        try{await db.SaveChangesAsync(ct);}
        catch(DbUpdateException e) when(e.InnerException is Microsoft.Data.SqlClient.SqlException{Number:2601 or 2627})
        {return new(PendingOwnerMfaOutcome.Unavailable);}
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.OrganizationMfa(UserId,ProtectedSecret,LastCounter,FailedCount)
            VALUES({ownerId},{pending.ProtectedSecret},{counter},0);
            UPDATE dbo.OrganizationEnrollment SET ConsumedUtc={now},AttemptsRemaining=0
            WHERE UserId={ownerId} AND EnrollmentId={enrollmentId};
            """,ct);
        var cleared=await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.CafeOwnerEnrollmentDrafts SET SessionDigest=NULL,SessionExpiresUtc=NULL
            WHERE BranchId={branchId} AND SessionDigest={digest}
            """,ct);
        if(cleared!=1)return new(PendingOwnerMfaOutcome.Unavailable);
        await tx.CommitAsync(ct);
        // No organization bearer here. The owner must use the ordinary username,
        // same password, and fresh TOTP via the existing normal sign-in.
        return new(PendingOwnerMfaOutcome.Verified,enrollmentId);
    }

    private static bool Same(Draft before,Draft? current)=>current is not null&&
        before.BranchId==current.BranchId&&before.OwnerId==current.OwnerId&&before.NormalizedLogin==current.NormalizedLogin&&
        before.PasswordVerifier==current.PasswordVerifier&&before.ContactPhone==current.ContactPhone&&before.PhoneNumber==current.PhoneNumber&&
        PendingOwnerPhoneWriter.CanonicalContact(current.ContactPhone)==current.PhoneNumber;
    private Task<Draft?> Read(byte[] digest,CancellationToken ct)=>
        db.Database.SqlQuery<Draft>($"""
            SELECT b.Id BranchId,z.OwnerId,e.NormalizedLogin,e.PasswordVerifier,e.ContactPhone,u.PhoneNumber
            FROM dbo.CafeOwnerEnrollmentDrafts e WITH(UPDLOCK,HOLDLOCK)
            JOIN dbo.Branches b ON b.Id=e.BranchId
            JOIN dbo.Businesses z ON z.Id=b.BusinessId
            JOIN dbo.AspNetUsers u ON u.Id=z.OwnerId
            WHERE e.SessionDigest={digest} AND e.SessionExpiresUtc>{clock.GetUtcNow()}
              AND e.PasswordChangedUtc IS NOT NULL AND e.ProfileSavedUtc IS NOT NULL AND e.ContactPhone IS NOT NULL
              AND b.OwnerAcceptance=0 AND z.Type=1 AND z.RecruitedById=e.IssuedById
              AND u.PhoneNumberConfirmed=1 AND u.PhoneNumber IS NOT NULL
              AND u.UserName IS NULL AND u.NormalizedUserName IS NULL AND u.PasswordHash IS NULL AND u.TwoFactorEnabled=0
              AND NOT EXISTS(SELECT 1 FROM dbo.OrganizationMfa m WHERE m.UserId=u.Id)
              AND NOT EXISTS(SELECT 1 FROM dbo.AspNetUserRoles r WHERE r.UserId=u.Id)
              AND NOT EXISTS(SELECT 1 FROM dbo.ScopedRoleAssignments a WHERE a.UserId=u.Id)
              AND EXISTS(SELECT 1 FROM dbo.AuditRecords a WHERE a.ActorId=e.IssuedById AND a.BranchId=b.Id
                   AND a.TargetId=b.Id AND a.TargetKind='Branch' AND a.Action='PendingOwnerRegistered')
            """).SingleOrDefaultAsync(ct);
    private Task<Enrollment?> ReadEnrollment(Guid owner,CancellationToken ct)=>
        db.Database.SqlQuery<Enrollment>($"""
            SELECT EnrollmentId,ProtectedSecret,ExpiresUtc,AttemptsRemaining,ConsumedUtc
            FROM dbo.OrganizationEnrollment WITH(UPDLOCK,HOLDLOCK) WHERE UserId={owner}
            """).SingleOrDefaultAsync(ct);
    private void EnsureFresh()
    {
        if(db.Database.CurrentTransaction is not null||db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh pending owner MFA context.");
    }
    private static string Base32(byte[] key)
    {
        const string alphabet="ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var value=new StringBuilder();int pending=0,available=0;
        foreach(var b in key){
            pending=(pending<<8)|b;available+=8;
            while(available>=5){available-=5;value.Append(alphabet[(pending>>available)&31]);}
            pending&=(1<<available)-1;
        }
        if(available>0)value.Append(alphabet[(pending<<(5-available))&31]);
        return value.ToString();
    }
}
