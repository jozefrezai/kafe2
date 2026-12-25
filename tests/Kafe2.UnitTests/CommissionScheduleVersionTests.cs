using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class CommissionScheduleVersionTests
{
    [Fact]
    public async Task DeniedRoleAndInvalidTierBandsFailBeforeDatabase()
    {
        await using var db=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>()
            .UseSqlServer("Server=offline.invalid;Database=Offline;Integrated Security=true").Options);
        var writer=new CommissionScheduleVersionWriter(db,TimeProvider.System);
        var token=OrganizationPortalBearer.Issue(OrganizationPortalRole.Manager);var input=new CommissionScheduleWriteRequest(Guid.NewGuid(),Guid.NewGuid(),1,
            [new(0,4999999,1000),new(5000000,null,800)]);
        Assert.Equal(CommissionScheduleWriteOutcome.Forbidden,(await writer.WriteAsync(null!,token,OrganizationPortalRole.Owner,input)).Outcome);
        Assert.Equal(CommissionScheduleWriteOutcome.Unauthorized,(await writer.WriteAsync(null!,null,OrganizationPortalRole.Manager,input)).Outcome);
        foreach(var bad in new CommissionScheduleWriteRequest[]{
            input with{ExpectedRevision=-1},input with{Bands=[]},input with{Bands=[new(1,null,1000)]},
            input with{Bands=[new(0,100,1000),new(102,null,800)]},input with{Bands=[new(0,100,1000),new(100,null,800)]},
            input with{Bands=[new(0,100,1000)]},input with{Bands=[new(0,null,10001)]},
            input with{Bands=[new(0,long.MaxValue,1000),new(long.MaxValue,null,800)]}})
            Assert.Equal(CommissionScheduleWriteOutcome.Invalid,(await writer.WriteAsync(null!,token,OrganizationPortalRole.Manager,bad)).Outcome);
    }
}
