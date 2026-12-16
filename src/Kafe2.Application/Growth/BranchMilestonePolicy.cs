namespace Kafe2.Application.Growth;

public enum BranchMilestoneKind { VisitCount=1, NetSpend=2, ReturnAfterIdle=3 }
public sealed record BranchMilestoneTerms(Guid VersionId,BranchMilestoneKind Kind,int VisitTarget,long SpendTargetRial,int IdleDays,
    DateTimeOffset PeriodFromUtc,DateTimeOffset PeriodUntilUtc);
public sealed record BranchVisitEvidence(int EarlierConfirmedVisits,long EarlierNetRial,long CurrentNetRial,
    DateTimeOffset? PreviousVisitUtc,DateTimeOffset ClosedUtc,bool ConfirmedAtThisBranch);
public readonly record struct BranchMilestoneResult(bool Award,string? StableEventKey=null);

public static class BranchMilestonePolicy
{
    public static BranchMilestoneResult Evaluate(BranchMilestoneTerms rule,BranchVisitEvidence e)
    {
        if(rule.VersionId==Guid.Empty||!Enum.IsDefined(rule.Kind)||e.EarlierConfirmedVisits<0||e.EarlierNetRial<0||e.CurrentNetRial<=0||
            !e.ConfirmedAtThisBranch||e.ClosedUtc.Offset!=TimeSpan.Zero||rule.PeriodFromUtc.Offset!=TimeSpan.Zero||
            rule.PeriodUntilUtc.Offset!=TimeSpan.Zero||rule.PeriodUntilUtc<=rule.PeriodFromUtc||e.ClosedUtc<rule.PeriodFromUtc||
            e.ClosedUtc>=rule.PeriodUntilUtc)return default;
        var passed=rule.Kind switch
        {
            BranchMilestoneKind.VisitCount=>rule.VisitTarget>0&&e.EarlierConfirmedVisits==rule.VisitTarget-1,
            BranchMilestoneKind.NetSpend=>rule.SpendTargetRial>0&&e.EarlierNetRial<rule.SpendTargetRial&&
                                         e.CurrentNetRial>=rule.SpendTargetRial-e.EarlierNetRial,
            BranchMilestoneKind.ReturnAfterIdle=>rule.IdleDays is >0 and <=3650&&e.PreviousVisitUtc is { } past&&past<=e.ClosedUtc&&
                                                  e.ClosedUtc-past>=TimeSpan.FromDays(rule.IdleDays),
            _=>false
        };
        return passed?new(true,$"growth:v1:club-milestone:{rule.VersionId:N}:{(int)rule.Kind}:{rule.PeriodFromUtc.UtcTicks}"):default;
    }
}

