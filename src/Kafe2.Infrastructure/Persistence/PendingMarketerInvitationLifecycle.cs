using System.Collections.Immutable;
namespace Kafe2.Infrastructure.Persistence;
public enum MarketerInvitationStatus { Created, Claimed, Consumed, Revoked, Expired, Exhausted }
public enum MarketerInvitationOutcome { Changed, Replayed, Invalid, Conflict, Terminal }
public sealed record MarketerInvitationTransition(MarketerInvitationOutcome Outcome,PendingMarketerInvitationLifecycle State);
// Receipt metadata from a trusted verifier only; never deserialize from a publicly supplied request.
public sealed record MarketerRecipientReceipt(Guid InvitationId,Guid TargetId,Guid CityId,Guid RecipientReference,
    Guid ProofId,string Purpose,DateTimeOffset VerifiedUtc)
{public override string ToString()=>nameof(MarketerRecipientReceipt);}
public sealed record MarketerPairingReceipt(Guid InvitationId,Guid TargetId,Guid CityId,Guid RecipientReference,
    Guid ClaimId,Guid RecipientProofId,Guid EnrollmentId,string Purpose,DateTimeOffset VerifiedUtc)
{public override string ToString()=>nameof(MarketerPairingReceipt);}
public sealed record MarketerRejectedAttempt(Guid InvitationId,Guid TargetId,Guid CityId,Guid RecipientReference,
    Guid AttemptId,Guid? ClaimId,string Purpose,DateTimeOffset ObservedUtc)
{public override string ToString()=>nameof(MarketerRejectedAttempt);}
public sealed record MarketerFailureObservation(Guid AttemptId,DateTimeOffset ObservedUtc)
{public override string ToString()=>nameof(MarketerFailureObservation);}
// Contract only. No persistence, authorization, secret generation, recipient proof or MFA verification.
public sealed record PendingMarketerInvitationLifecycle
{
    public const string RecipientPurpose="MarketerInvitation.Recipient.v1",PairingPurpose="MarketerInvitation.Pairing.v1";
    public const int FailureCap=5;
    public static bool Accepted=>false;
    private PendingMarketerInvitationLifecycle(){}
    public Guid InvitationId{get;private init;}
    public Guid IssuerId{get;private init;}
    public Guid RequestId{get;private init;}
    public Guid TargetId{get;private init;}
    public Guid CityId{get;private init;}
    public Guid RecipientReference{get;private init;}
    public string NormalizedLogin{get;private init;}="";
    public MarketerInvitationStatus Status{get;private init;}
    public DateTimeOffset CreatedUtc{get;private init;}
    public DateTimeOffset ExpiresUtc{get;private init;}
    public DateTimeOffset LastTransitionUtc{get;private init;}
    public Guid? ClaimId{get;private init;}
    public Guid? RecipientProofId{get;private init;}
    public DateTimeOffset? RecipientVerifiedUtc{get;private init;}
    public DateTimeOffset? ClaimedUtc{get;private init;}
    public DateTimeOffset? ClaimExpiresUtc{get;private init;}
    public Guid? EnrollmentId{get;private init;}
    public DateTimeOffset? PairingVerifiedUtc{get;private init;}
    public ImmutableArray<MarketerFailureObservation> ClaimFailures{get;private init;}=[];
    public ImmutableArray<MarketerFailureObservation> PairingFailures{get;private init;}=[];
    public override string ToString()=>nameof(PendingMarketerInvitationLifecycle);
    public static PendingMarketerInvitationLifecycle? Create(Guid invitation,Guid issuer,Guid request,Guid target,Guid city,
        Guid recipientReference,string normalizedLogin,DateTimeOffset now,DateTimeOffset expires)
    {
        if(new[]{invitation,issuer,request,target,city,recipientReference}.Any(id=>id==Guid.Empty)||issuer==target||
            CafeOwnerEnrollmentCredentials.NormalizeLogin(normalizedLogin)!=normalizedLogin||string.IsNullOrEmpty(normalizedLogin)||
            now.Offset!=TimeSpan.Zero||expires.Offset!=TimeSpan.Zero||expires<=now||expires-now>TimeSpan.FromHours(48))return null;
        return new(){InvitationId=invitation,IssuerId=issuer,RequestId=request,TargetId=target,CityId=city,
            RecipientReference=recipientReference,NormalizedLogin=normalizedLogin,Status=MarketerInvitationStatus.Created,
            CreatedUtc=now,ExpiresUtc=expires,LastTransitionUtc=now};
    }
    // A future writer must load unique (issuer,request) and enforce exact identity atomically.
    public bool MatchesCreateCommand(Guid issuer,Guid request,Guid city,Guid recipientReference,string normalizedLogin)=>
        IssuerId==issuer&&RequestId==request&&CityId==city&&RecipientReference==recipientReference&&NormalizedLogin==normalizedLogin;
    private bool Bound(Guid invitation,Guid target,Guid city,Guid recipient)=>InvitationId==invitation&&TargetId==target&&CityId==city&&RecipientReference==recipient;
    private bool Active=>Status is MarketerInvitationStatus.Created or MarketerInvitationStatus.Claimed;
    private bool Clock(DateTimeOffset now)=>now.Offset==TimeSpan.Zero&&now>=LastTransitionUtc;
    private static bool Recent(DateTimeOffset observed,DateTimeOffset lower,DateTimeOffset now)=>
        observed.Offset==TimeSpan.Zero&&observed>=lower&&observed<=now&&now-observed<TimeSpan.FromMinutes(5);
    public PendingMarketerInvitationLifecycle ObserveExpiry(DateTimeOffset now)=>Clock(now)&&Active&&
        now>=(Status==MarketerInvitationStatus.Claimed?ClaimExpiresUtc!.Value:ExpiresUtc)
        ?this with {Status=MarketerInvitationStatus.Expired,LastTransitionUtc=now}:this;
    private MarketerInvitationTransition Result(MarketerInvitationOutcome outcome)=>new(outcome,this);
    private MarketerInvitationTransition Changed(PendingMarketerInvitationLifecycle state)=>new(MarketerInvitationOutcome.Changed,state);
    public MarketerInvitationTransition RejectAttempt(MarketerRejectedAttempt receipt,DateTimeOffset now)
    {
        if(!Clock(now)||receipt.ObservedUtc.Offset!=TimeSpan.Zero||receipt.AttemptId==Guid.Empty||
          !Bound(receipt.InvitationId,receipt.TargetId,receipt.CityId,receipt.RecipientReference))return Result(MarketerInvitationOutcome.Invalid);
        var recipient=receipt.Purpose==RecipientPurpose&&receipt.ClaimId is null;
        var pairing=receipt.Purpose==PairingPurpose&&ClaimId is Guid claim&&receipt.ClaimId==claim;
        if(!recipient&&!pairing)return Result(MarketerInvitationOutcome.Invalid);
        var old=(recipient?ClaimFailures:PairingFailures).FirstOrDefault(f=>f.AttemptId==receipt.AttemptId);
        if(old is not null)return Result(old.ObservedUtc==receipt.ObservedUtc?MarketerInvitationOutcome.Replayed:MarketerInvitationOutcome.Conflict);
        if((recipient?PairingFailures:ClaimFailures).Any(f=>f.AttemptId==receipt.AttemptId))return Result(MarketerInvitationOutcome.Conflict);
        var current=ObserveExpiry(now);if(!current.Active)return new(MarketerInvitationOutcome.Terminal,current);
        if(recipient&&Status!=MarketerInvitationStatus.Created||pairing&&Status!=MarketerInvitationStatus.Claimed||
            !Recent(receipt.ObservedUtc,recipient?CreatedUtc:ClaimedUtc!.Value,now))return Result(MarketerInvitationOutcome.Invalid);
        var failures=(recipient?ClaimFailures:PairingFailures).Add(new MarketerFailureObservation(receipt.AttemptId,receipt.ObservedUtc));
        return Changed(this with{ClaimFailures=recipient?failures:ClaimFailures,PairingFailures=pairing?failures:PairingFailures,
            Status=failures.Length>=FailureCap?MarketerInvitationStatus.Exhausted:Status,LastTransitionUtc=now});
    }
    public MarketerInvitationTransition Claim(MarketerRecipientReceipt receipt,Guid claimId,DateTimeOffset now)
    {
        if(!Clock(now)||receipt.VerifiedUtc.Offset!=TimeSpan.Zero||claimId==Guid.Empty||receipt.ProofId==Guid.Empty||receipt.Purpose!=RecipientPurpose||
            !Bound(receipt.InvitationId,receipt.TargetId,receipt.CityId,receipt.RecipientReference))return Result(MarketerInvitationOutcome.Invalid);
        var current=ObserveExpiry(now);if(!current.Active)return new(MarketerInvitationOutcome.Terminal,current);
        if(Status==MarketerInvitationStatus.Claimed)return Result(ClaimId==claimId&&RecipientProofId==receipt.ProofId&&
            RecipientVerifiedUtc==receipt.VerifiedUtc?MarketerInvitationOutcome.Replayed:MarketerInvitationOutcome.Conflict);
        if(!Recent(receipt.VerifiedUtc,CreatedUtc,now))return Result(MarketerInvitationOutcome.Invalid);
        var deadline=ExpiresUtc-now<=TimeSpan.FromMinutes(10)?ExpiresUtc:now.AddMinutes(10);
        return Changed(this with{Status=MarketerInvitationStatus.Claimed,ClaimId=claimId,RecipientProofId=receipt.ProofId,
            RecipientVerifiedUtc=receipt.VerifiedUtc,ClaimedUtc=now,ClaimExpiresUtc=deadline,LastTransitionUtc=now});
    }
    public MarketerInvitationTransition Consume(MarketerPairingReceipt receipt,DateTimeOffset now)
    {
        if(!Clock(now)||receipt.VerifiedUtc.Offset!=TimeSpan.Zero||receipt.EnrollmentId==Guid.Empty||receipt.Purpose!=PairingPurpose||ClaimId!=receipt.ClaimId||
            RecipientProofId!=receipt.RecipientProofId||!Bound(receipt.InvitationId,receipt.TargetId,receipt.CityId,receipt.RecipientReference))
            return Result(MarketerInvitationOutcome.Invalid);
        if(Status==MarketerInvitationStatus.Consumed)return Result(EnrollmentId==receipt.EnrollmentId&&PairingVerifiedUtc==receipt.VerifiedUtc?
            MarketerInvitationOutcome.Replayed:MarketerInvitationOutcome.Conflict);
        var current=ObserveExpiry(now);if(!current.Active)return new(MarketerInvitationOutcome.Terminal,current);
        if(Status!=MarketerInvitationStatus.Claimed||!Recent(receipt.VerifiedUtc,ClaimedUtc!.Value,now))return Result(MarketerInvitationOutcome.Invalid);
        return Changed(this with{Status=MarketerInvitationStatus.Consumed,EnrollmentId=receipt.EnrollmentId,PairingVerifiedUtc=receipt.VerifiedUtc,LastTransitionUtc=now});
    }
    // Current session and grant must be independently verified by the future writer.
    public MarketerInvitationTransition Revoke(Guid issuer,DateTimeOffset now)
    {
        if(!Clock(now)||IssuerId!=issuer)return Result(MarketerInvitationOutcome.Invalid);
        if(Status==MarketerInvitationStatus.Revoked)return Result(MarketerInvitationOutcome.Replayed);
        var current=ObserveExpiry(now);if(!current.Active)return new(MarketerInvitationOutcome.Terminal,current);
        return Changed(this with{Status=MarketerInvitationStatus.Revoked,LastTransitionUtc=now});
    }
}
