using Kafe2.Infrastructure.Persistence;
using Xunit;
namespace Kafe2.UnitTests;
public sealed class PendingMarketerInvitationLifecycleTests
{
    private static readonly DateTimeOffset Now=new(2026,12,23,9,0,0,TimeSpan.Zero);
    private static PendingMarketerInvitationLifecycle Draft(TimeSpan? ttl=null)=>PendingMarketerInvitationLifecycle.Create(
        Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),"MARKETER-ONE",Now,Now.Add(ttl??TimeSpan.FromHours(1)))!;
    private static MarketerRecipientReceipt Proof(PendingMarketerInvitationLifecycle d,DateTimeOffset t)=>new(d.InvitationId,d.TargetId,d.CityId,d.RecipientReference,Guid.NewGuid(),PendingMarketerInvitationLifecycle.RecipientPurpose,t);
    private static MarketerPairingReceipt Completion(PendingMarketerInvitationLifecycle d,DateTimeOffset t)=>new(d.InvitationId,d.TargetId,d.CityId,d.RecipientReference,d.ClaimId!.Value,d.RecipientProofId!.Value,Guid.NewGuid(),PendingMarketerInvitationLifecycle.PairingPurpose,t);
    private static MarketerRejectedAttempt Failure(PendingMarketerInvitationLifecycle d,DateTimeOffset t)=>new(d.InvitationId,d.TargetId,d.CityId,d.RecipientReference,Guid.NewGuid(),d.ClaimId,d.ClaimId is null?PendingMarketerInvitationLifecycle.RecipientPurpose:PendingMarketerInvitationLifecycle.PairingPurpose,t);
    [Fact] public void CreationClosedExactCommandAndNoSecrets()
    {
        Assert.False(PendingMarketerInvitationLifecycle.Accepted);var d=Draft();
        Assert.Equal(MarketerInvitationStatus.Created,d.Status);Assert.Null(d.ClaimId);Assert.Null(d.EnrollmentId);
        Assert.Empty(d.ClaimFailures);Assert.Empty(d.PairingFailures);
        Assert.True(d.MatchesCreateCommand(d.IssuerId,d.RequestId,d.CityId,d.RecipientReference,d.NormalizedLogin));
        Assert.False(d.MatchesCreateCommand(Guid.NewGuid(),d.RequestId,d.CityId,d.RecipientReference,d.NormalizedLogin));
        Assert.False(d.MatchesCreateCommand(d.IssuerId,d.RequestId,Guid.NewGuid(),d.RecipientReference,d.NormalizedLogin));
        Assert.False(d.MatchesCreateCommand(d.IssuerId,d.RequestId,d.CityId,Guid.NewGuid(),d.NormalizedLogin));
        Assert.False(d.MatchesCreateCommand(d.IssuerId,d.RequestId,d.CityId,d.RecipientReference,"MARKETER-TWO"));
        Assert.Equal(nameof(PendingMarketerInvitationLifecycle),d.ToString());
        Assert.Equal(nameof(MarketerRecipientReceipt),Proof(d,Now).ToString());
        Assert.Null(PendingMarketerInvitationLifecycle.Create(d.InvitationId,d.IssuerId,d.RequestId,d.IssuerId,d.CityId,d.RecipientReference,d.NormalizedLogin,Now,d.ExpiresUtc));
        Assert.Null(PendingMarketerInvitationLifecycle.Create(d.InvitationId,d.IssuerId,Guid.Empty,d.TargetId,d.CityId,d.RecipientReference,d.NormalizedLogin,Now,d.ExpiresUtc));
        Assert.Null(PendingMarketerInvitationLifecycle.Create(d.InvitationId,d.IssuerId,d.RequestId,d.TargetId,d.CityId,d.RecipientReference,"marketer-one",Now,d.ExpiresUtc));
        Assert.Null(PendingMarketerInvitationLifecycle.Create(d.InvitationId,d.IssuerId,d.RequestId,d.TargetId,d.CityId,d.RecipientReference,d.NormalizedLogin,Now,Now.AddHours(49)));
        Assert.Null(PendingMarketerInvitationLifecycle.Create(d.InvitationId,d.IssuerId,d.RequestId,d.TargetId,d.CityId,d.RecipientReference,d.NormalizedLogin,Now,Now));
    }
    [Fact] public void ClaimAlwaysRequiresExactBoundPurposeAndRecentReceipt()
    {
        var d=Draft();var now=Now.AddMinutes(6);var receipt=Proof(d,now);var claim=Guid.NewGuid();
        foreach(var wrong in new[]{receipt with {InvitationId=Guid.NewGuid()},receipt with {TargetId=Guid.NewGuid()},receipt with {CityId=Guid.NewGuid()},receipt with {RecipientReference=Guid.NewGuid()},receipt with {ProofId=Guid.Empty},receipt with {Purpose="OwnerInvitation.Recipient.v1"},receipt with {VerifiedUtc=now.AddMinutes(1)},receipt with {VerifiedUtc=now.AddMinutes(-5)}})
        {
            var invalid=d.Claim(wrong,claim,now);Assert.Equal(MarketerInvitationOutcome.Invalid,invalid.Outcome);Assert.Same(d,invalid.State);
        }
        var good=d.Claim(receipt,claim,now);Assert.Equal(MarketerInvitationOutcome.Changed,good.Outcome);
        var c=good.State;Assert.Equal(MarketerInvitationStatus.Claimed,c.Status);Assert.Equal(claim,c.ClaimId);Assert.Equal(receipt.ProofId,c.RecipientProofId);
        Assert.Equal(now.AddMinutes(10),c.ClaimExpiresUtc);Assert.Same(c,c.Claim(receipt,claim,now).State);
        Assert.Equal(MarketerInvitationOutcome.Replayed,c.Claim(receipt,claim,now).Outcome);
        Assert.Equal(MarketerInvitationOutcome.Conflict,c.Claim(receipt,Guid.NewGuid(),now).Outcome);
        Assert.Equal(MarketerInvitationOutcome.Conflict,c.Claim(receipt with {ProofId=Guid.NewGuid()},claim,now).Outcome);
        Assert.Equal(MarketerInvitationOutcome.Invalid,c.Claim(receipt with {VerifiedUtc=now.ToOffset(TimeSpan.FromHours(1))},claim,now).Outcome);
    }
    [Fact] public void ClaimFailureCapAndDuplicateAttemptDoNotAllowAnotherClaim()
    {
        var d=Draft();var failed=Failure(d,Now);var first=d.RejectAttempt(failed,Now);
        Assert.Equal(MarketerInvitationOutcome.Changed,first.Outcome);d=first.State;Assert.Single(d.ClaimFailures);
        Assert.Equal(MarketerInvitationOutcome.Replayed,d.RejectAttempt(failed,Now).Outcome);
        Assert.Equal(MarketerInvitationOutcome.Conflict,d.RejectAttempt(failed with {ObservedUtc=Now.AddSeconds(1)},Now.AddSeconds(1)).Outcome);
        Assert.Equal(MarketerInvitationOutcome.Invalid,d.RejectAttempt(failed with {ObservedUtc=Now.ToOffset(TimeSpan.FromHours(1))},Now).Outcome);
        Assert.Equal(MarketerInvitationOutcome.Invalid,d.RejectAttempt(Failure(d,Now) with {RecipientReference=Guid.NewGuid()},Now).Outcome);
        for(int i=1;i<5;i++)d=d.RejectAttempt(Failure(d,Now),Now).State;
        Assert.Equal(5,d.ClaimFailures.Length);Assert.Equal(MarketerInvitationStatus.Exhausted,d.Status);
        Assert.Equal(MarketerInvitationOutcome.Terminal,d.Claim(Proof(d,Now),Guid.NewGuid(),Now).Outcome);
        Assert.Equal(MarketerInvitationOutcome.Replayed,d.RejectAttempt(failed,Now).Outcome);
        Assert.Equal(MarketerInvitationOutcome.Terminal,d.RejectAttempt(Failure(d,Now),Now).Outcome);
    }
    [Fact] public void PairingHasSeparateBoundAttemptCapAndNoCrossPhaseReplay()
    {
        var d=Draft();var failed=Failure(d,Now);d=d.RejectAttempt(failed,Now).State;
        d=d.Claim(Proof(d,Now),Guid.NewGuid(),Now).State;Assert.Single(d.ClaimFailures);Assert.Empty(d.PairingFailures);
        var pairing=Failure(d,Now);
        Assert.Equal(MarketerInvitationOutcome.Invalid,d.RejectAttempt(pairing with {ClaimId=Guid.NewGuid()},Now).Outcome);
        Assert.Equal(MarketerInvitationOutcome.Conflict,d.RejectAttempt(pairing with {AttemptId=failed.AttemptId},Now).Outcome);
        for(int i=0;i<5;i++)d=d.RejectAttempt(Failure(d,Now),Now).State;
        Assert.Single(d.ClaimFailures);Assert.Equal(5,d.PairingFailures.Length);
        Assert.Equal(MarketerInvitationStatus.Exhausted,d.Status);
        Assert.Equal(MarketerInvitationOutcome.Terminal,d.Consume(Completion(d,Now),Now).Outcome);
    }
    [Fact] public void ConsumptionRequiresExactClaimAndPairingReceiptAndCannotRepeatActivation()
    {
        var d=Draft();var receipt=new MarketerPairingReceipt(d.InvitationId,d.TargetId,d.CityId,d.RecipientReference,Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),PendingMarketerInvitationLifecycle.PairingPurpose,Now);
        Assert.Equal(MarketerInvitationOutcome.Invalid,d.Consume(receipt,Now).Outcome);
        d=d.Claim(Proof(d,Now),Guid.NewGuid(),Now).State;var paired=Completion(d,Now);
        foreach(var wrong in new[]{paired with {ClaimId=Guid.NewGuid()},paired with {RecipientProofId=Guid.NewGuid()},paired with {RecipientReference=Guid.NewGuid()},paired with {EnrollmentId=Guid.Empty},paired with {Purpose="OwnerPairing"},paired with {VerifiedUtc=Now.AddSeconds(-1)},paired with {VerifiedUtc=Now.AddSeconds(1)}})
            Assert.Equal(MarketerInvitationOutcome.Invalid,d.Consume(wrong,Now).Outcome);
        var result=d.Consume(paired,Now);Assert.Equal(MarketerInvitationOutcome.Changed,result.Outcome);var ended=result.State;
        Assert.Equal(MarketerInvitationStatus.Consumed,ended.Status);Assert.Equal(paired.EnrollmentId,ended.EnrollmentId);
        Assert.Equal(MarketerInvitationOutcome.Replayed,ended.Consume(paired,Now.AddHours(2)).Outcome);
        Assert.Equal(MarketerInvitationOutcome.Conflict,ended.Consume(paired with {EnrollmentId=Guid.NewGuid()},Now).Outcome);
        Assert.Equal(MarketerInvitationOutcome.Invalid,ended.Consume(paired with {VerifiedUtc=Now.ToOffset(TimeSpan.FromHours(1))},Now).Outcome);
        Assert.Equal(MarketerInvitationOutcome.Terminal,ended.Revoke(ended.IssuerId,Now).Outcome);
        Assert.Same(ended,ended.ObserveExpiry(Now.AddHours(2)));
    }
    [Fact] public void RevocationIsIssuerBoundIdempotentAndTerminal()
    {
        foreach(bool claimed in new[]{false,true})
        {
            var d=Draft();if(claimed)d=d.Claim(Proof(d,Now),Guid.NewGuid(),Now).State;
            Assert.Equal(MarketerInvitationOutcome.Invalid,d.Revoke(Guid.NewGuid(),Now).Outcome);
            var revoke=d.Revoke(d.IssuerId,Now);Assert.Equal(MarketerInvitationOutcome.Changed,revoke.Outcome);
            d=revoke.State;Assert.Equal(MarketerInvitationStatus.Revoked,d.Status);
            Assert.Equal(MarketerInvitationOutcome.Replayed,d.Revoke(d.IssuerId,Now).Outcome);
            Assert.Equal(MarketerInvitationOutcome.Terminal,d.Claim(Proof(d,Now),Guid.NewGuid(),Now).Outcome);
            if(claimed)Assert.Equal(MarketerInvitationOutcome.Terminal,d.Consume(Completion(d,Now),Now).Outcome);
        }
    }
    [Fact] public void InvitationAndClaimDeadlinesAreExclusiveAndShorterWins()
    {
        var d=Draft(TimeSpan.FromMinutes(2));var end=d.ExpiresUtc;
        Assert.Same(d,d.ObserveExpiry(end.AddTicks(-1)));Assert.Equal(MarketerInvitationStatus.Expired,d.ObserveExpiry(end).Status);
        Assert.Equal(MarketerInvitationOutcome.Terminal,d.Claim(Proof(d,end),Guid.NewGuid(),end).Outcome);
        var claimed=d.Claim(Proof(d,Now),Guid.NewGuid(),Now).State;Assert.Equal(end,claimed.ClaimExpiresUtc);
        Assert.Equal(MarketerInvitationOutcome.Terminal,claimed.Consume(Completion(claimed,end),end).Outcome);
        var longer=Draft().Claim(Proof(Draft(),Now),Guid.NewGuid(),Now);Assert.Equal(MarketerInvitationOutcome.Invalid,longer.Outcome);
        var one=Draft();var c=one.Claim(Proof(one,Now),Guid.NewGuid(),Now).State;
        Assert.Equal(Now.AddMinutes(10),c.ClaimExpiresUtc);Assert.Equal(MarketerInvitationStatus.Expired,c.ObserveExpiry(Now.AddMinutes(10)).Status);
    }
    [Fact] public void BackwardClockAndStaleOrFutureAttemptsNeverChangeState()
    {
        var d=Draft();var t=Now.AddMinutes(6);
        Assert.Equal(MarketerInvitationOutcome.Invalid,d.RejectAttempt(Failure(d,t.AddMinutes(-5)),t).Outcome);
        Assert.Equal(MarketerInvitationOutcome.Invalid,d.RejectAttempt(Failure(d,t.AddTicks(1)),t).Outcome);
        var later=d.RejectAttempt(Failure(d,t),t).State;
        Assert.Equal(MarketerInvitationOutcome.Invalid,later.Revoke(d.IssuerId,t.AddTicks(-1)).Outcome);
        Assert.Equal(MarketerInvitationOutcome.Invalid,later.Claim(Proof(later,t),Guid.NewGuid(),t.ToOffset(TimeSpan.FromHours(3))).Outcome);
        Assert.Same(later,later.ObserveExpiry(t.AddTicks(-1)));
    }
}
