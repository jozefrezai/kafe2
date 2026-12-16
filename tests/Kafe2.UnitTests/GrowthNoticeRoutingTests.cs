using Kafe2.Application.Growth;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class GrowthNoticeRoutingTests
{
    private static readonly DateTimeOffset Now=new(2026,12,14,9,0,0,TimeSpan.Zero);
    private static NoticeRoutingInput Input=>new(Now,TimeZoneInfo.Utc,null,null,2,0,5,null,false,false,
        [new(NoticeChannel.Sms,Now.AddDays(-1),null,true,true),new(NoticeChannel.Inbox,Now.AddDays(-1),null,true,true)]);
    [Fact]
    public void RevokedFirstChannelAndUnavailableProviderNeverReceiveMessage()
    {
        var route=Input;
        Assert.Equal(NoticeChannel.Sms,NoticeRoutingPolicy.Choose(route).Channel);
        route=route with {Candidates=[route.Candidates[0] with {RevokedUtc=Now},route.Candidates[1]]};
        Assert.Equal(NoticeChannel.Inbox,NoticeRoutingPolicy.Choose(route).Channel);
        route=route with {Candidates=[route.Candidates[0],route.Candidates[1] with {ProviderAvailable=false}]};
        Assert.Equal(NoticeDecision.NoConsent,NoticeRoutingPolicy.Choose(route).Decision);
    }
    [Fact]
    public void OvernightSilenceUsesLocalTimeAndEndIsExclusive()
    {
        var zone=TimeZoneInfo.CreateCustomTimeZone("Fixture",TimeSpan.FromHours(3.5),"Fixture","Fixture");
        var quiet=Input with {TimeZone=zone,QuietFrom=new(22,0),QuietUntil=new(7,0),NowUtc=Now.AddHours(11)};
        Assert.Equal(NoticeDecision.QuietHours,NoticeRoutingPolicy.Choose(quiet).Decision);
        var end=new DateTimeOffset(2026,12,15,3,30,0,TimeSpan.Zero);
        Assert.Equal(NoticeDecision.Route,NoticeRoutingPolicy.Choose(quiet with {NowUtc=end}).Decision);
    }
    [Fact]
    public void MissingSavedAreaCooldownAndDailyCountBlockWithoutUsingLiveLocation()
    {
        Assert.Equal(NoticeDecision.AreaUnknown,NoticeRoutingPolicy.Choose(Input with {RequiresAreaMatch=true}).Decision);
        Assert.Equal(NoticeDecision.LimitReached,NoticeRoutingPolicy.Choose(Input with {TodayCount=2}).Decision);
        Assert.Equal(NoticeDecision.LimitReached,NoticeRoutingPolicy.Choose(Input with {LastSentUtc=Now.AddMinutes(-4)}).Decision);
        Assert.Equal(NoticeDecision.Route,NoticeRoutingPolicy.Choose(Input with {LastSentUtc=Now.AddMinutes(-5)}).Decision);
    }
}

