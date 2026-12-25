using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class PendingCafeRegistrationTests
{
    [Fact]
    public async Task ShapeErrorsAndMalformedSessionFailBeforeOpeningDatabase()
    {
        await using var db = new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>()
            .UseSqlServer("Server=offline.invalid;Database=Offline;Integrated Security=true").Options);
        var writer = new PendingCafeRegistrationWriter(db,TimeProvider.System);
        var bearer = OrganizationPortalBearer.Issue(OrganizationPortalRole.Marketer);
        var req = new PendingCafeRegistrationRequest(Guid.NewGuid(),Guid.NewGuid(),"Cafe","Address",28.9m,50.8m,
            "owner-test","Synthetic-Password");
        Assert.Equal(PendingCafeRegistrationOutcome.Unauthorized,(await writer.RegisterAsync(null!,null,req)).Outcome);
        Assert.Equal(PendingCafeRegistrationOutcome.Invalid,(await writer.RegisterAsync(null!,bearer,req with{RequestId=Guid.Empty})).Outcome);
        Assert.Equal(PendingCafeRegistrationOutcome.Invalid,(await writer.RegisterAsync(null!,bearer,req with{OwnerLogin="bad"})).Outcome);
        Assert.Equal(PendingCafeRegistrationOutcome.Invalid,(await writer.RegisterAsync(null!,bearer,req with{OwnerPassword="short"})).Outcome);
        Assert.Equal(PendingCafeRegistrationOutcome.Invalid,(await writer.RegisterAsync(null!,bearer,req with{Latitude=null})).Outcome);
        Assert.Equal(PendingCafeRegistrationOutcome.Invalid,(await writer.RegisterAsync(null!,bearer,req with{Longitude=181m})).Outcome);
        Assert.Equal(PendingCafeRegistrationOutcome.Unauthorized,(await writer.RegisterAsync(null!,bearer,req)).Outcome);
        Assert.Equal(System.Data.ConnectionState.Closed,db.Database.GetDbConnection().State);
        Assert.DoesNotContain(req.OwnerPassword!,req.ToString());
        Assert.DoesNotContain(req.OwnerLogin!,req.ToString());
    }
}
