using System.Data;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;
namespace Kafe2.UnitTests;
public sealed class ManagerOfferPortalFenceTests
{
    [Fact]
    public void ExistingWindowSemanticsAreReevaluatedAtBoundary()
    {
        var day=new DateOnly(2026,12,23);var morning=new TimeOnly(8,0);var noon=new TimeOnly(12,0);
        bool W(ManagerOfferCommand c,DateOnly last,TimeOnly start,TimeOnly end,DateOnly d,TimeOnly t)=>OfferWorkflow.ManagerWindowAllows(c,last,start,end,d,t);
        Assert.True(W(ManagerOfferCommand.Approve,day,morning,noon,day,new(11,59,59)));
        Assert.False(W(ManagerOfferCommand.Approve,day,morning,noon,day,noon));
        Assert.True(W(ManagerOfferCommand.Reject,day,morning,noon,day,noon));
        Assert.True(W(ManagerOfferCommand.Stop,day,morning,noon,day,noon));
        Assert.True(W(ManagerOfferCommand.Stop,day,new(22,0),new(2,0),day.AddDays(1),new(1,59,59)));
        Assert.False(W(ManagerOfferCommand.Stop,day,new(22,0),new(2,0),day.AddDays(1),new(2,0)));
        Assert.False(W(ManagerOfferCommand.Approve,day,new(22,0),new(2,0),day.AddDays(1),new(1,0)));
        Assert.False(W(ManagerOfferCommand.Reject,day,morning,noon,day.AddDays(1),new(0,0)));
    }
    [Fact]
    public async Task DeniedPortalCasesNeverOpenConnection()
    {
        var options=new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer("Server=offline.invalid;Database=OfflineOnly;Integrated Security=true;Connect Timeout=1").Options;
        using var db=new KafeDbContext(options);using var other=new KafeDbContext(options);
        var clock=TimeProvider.System;var now=clock.GetUtcNow();var valid=new OrganizationSessionPrincipal(Guid.NewGuid(),now.AddMinutes(2));
        var sessions=new OrganizationSessions(db,clock,null!,null!); var wrongContext=new OrganizationSessions(other,clock,null!,null!);
        var wf=new OfferWorkflow(db,clock);var good=OrganizationPortalBearer.Issue(OrganizationPortalRole.Manager);
        var bad=OrganizationPortalBearer.Issue(OrganizationPortalRole.Marketer);var id=Guid.NewGuid();var version=new byte[8];
        foreach(var command in Enum.GetValues<ManagerOfferCommand>()){
            Assert.Equal(OfferWriteOutcome.Unauthorized,await wf.ReviewForManagerPortalAsync(wrongContext,good,valid,id,version,command));
            Assert.Equal(OfferWriteOutcome.Unauthorized,await wf.ReviewForManagerPortalAsync(sessions,bad,valid,id,version,command));
            Assert.Equal(OfferWriteOutcome.Unauthorized,await wf.ReviewForManagerPortalAsync(sessions,good,new(Guid.Empty,valid.ExpiresUtc),id,version,command));
            Assert.Equal(OfferWriteOutcome.Unauthorized,await wf.ReviewForManagerPortalAsync(sessions,good,new(valid.UserId,now),id,version,command));
            Assert.Equal(OfferWriteOutcome.Invalid,await wf.ReviewForManagerPortalAsync(sessions,good,valid,id,new byte[7],command));
        }
        Assert.Equal(ConnectionState.Closed,db.Database.GetDbConnection().State);Assert.Equal(ConnectionState.Closed,other.Database.GetDbConnection().State);
    }
}
