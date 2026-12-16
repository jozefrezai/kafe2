namespace Kafe2.Application.Growth;

public enum NoticeChannel { Inbox=1, Browser=2, Sms=3, Email=4 }
public enum NoticeDecision { Route, NoConsent, QuietHours, LimitReached, AreaUnknown, Invalid }
public sealed record NoticeChannelChoice(NoticeChannel Channel, DateTimeOffset GrantedUtc, DateTimeOffset? RevokedUtc,
    bool SubscriptionActive, bool ProviderAvailable);
public sealed record NoticeRoutingInput(DateTimeOffset NowUtc, TimeZoneInfo TimeZone, TimeOnly? QuietFrom,
    TimeOnly? QuietUntil, int DailyLimit, int TodayCount, int CooldownMinutes, DateTimeOffset? LastSentUtc,
    bool RequiresAreaMatch, bool HasStoredAreaMatch, IReadOnlyList<NoticeChannelChoice> Candidates);
public readonly record struct NoticeRoutingResult(NoticeDecision Decision, NoticeChannel? Channel=null);

/// <summary>Pure selection; callers must serialize enqueue and recheck consent at actual dispatch.</summary>
public static class NoticeRoutingPolicy
{
    public static NoticeRoutingResult Choose(NoticeRoutingInput input)
    {
        if(input.NowUtc.Offset!=TimeSpan.Zero||input.DailyLimit<0||input.TodayCount<0||input.CooldownMinutes<0||
           input.QuietFrom.HasValue!=input.QuietUntil.HasValue||input.QuietFrom is not null&&input.QuietFrom==input.QuietUntil||
           input.Candidates.Any(c=>!Enum.IsDefined(c.Channel))||
           input.Candidates.Select(c=>c.Channel).Distinct().Count()!=input.Candidates.Count)
            return new(NoticeDecision.Invalid);
        if(input.RequiresAreaMatch&&!input.HasStoredAreaMatch)return new(NoticeDecision.AreaUnknown);
        if(input.TodayCount>=input.DailyLimit||
            input.LastSentUtc is { } last&&input.NowUtc-last<TimeSpan.FromMinutes(input.CooldownMinutes))
            return new(NoticeDecision.LimitReached);
        if(input.QuietFrom is { } start&&input.QuietUntil is { } end)
        {
            var local=TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(input.NowUtc,input.TimeZone).DateTime);
            var quiet=start<end ? local>=start&&local<end : local>=start||local<end;
            if(quiet)return new(NoticeDecision.QuietHours);
        }
        foreach(var c in input.Candidates)
            if(c.ProviderAvailable&&c.SubscriptionActive&&c.GrantedUtc<=input.NowUtc&&
                (c.RevokedUtc is null||c.RevokedUtc>input.NowUtc))
                return new(NoticeDecision.Route,c.Channel);
        return new(NoticeDecision.NoConsent);
    }
}

