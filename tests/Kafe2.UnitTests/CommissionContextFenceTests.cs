using System.Data;
using System.Data.Common;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class CommissionContextFenceTests
{
    // An intercepted attempt is a deterministic failure BEFORE any network access.
    private sealed class NeverConnect : DbConnectionInterceptor
    {
        public int Attempts { get; private set; }
        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection,
            ConnectionEventData eventData,InterceptionResult result,CancellationToken cancellationToken=default)
        {
            Attempts++;
            throw new InvalidOperationException("Commission context fence attempted a forbidden connection.");
        }
        public override InterceptionResult ConnectionOpening(DbConnection connection,
            ConnectionEventData eventData,InterceptionResult result)
        {
            Attempts++;
            throw new InvalidOperationException("Commission context fence attempted a forbidden connection.");
        }
    }

    [Theory]
    [InlineData(OrganizationPortalRole.Manager)]
    [InlineData(OrganizationPortalRole.Marketer)]
    public async Task ForeignSessionContextIsRejectedBeforeConnection(OrganizationPortalRole portal)
    {
        var guard=new NeverConnect();
        KafeDbContext NewContext()=>new(new DbContextOptionsBuilder<KafeDbContext>()
            .UseSqlServer("Server=offline.invalid;Database=Offline;Integrated Security=true")
            .AddInterceptors(guard).Options);
        await using var db=NewContext();
        await using var foreign=NewContext();
        var clock=TimeProvider.System;
        var sessions=new OrganizationSessions(foreign,clock,new EphemeralDataProtectionProvider(),new PasswordHasher<KafeUser>());
        var request=new CommissionScheduleWriteRequest(Guid.NewGuid(),Guid.NewGuid(),1,[new MoneyBand(0,null,800)]);
        var outcome=await new CommissionScheduleVersionWriter(db,clock)
            .WriteAsync(sessions,OrganizationPortalBearer.Issue(portal),portal,request);
        Assert.Equal(CommissionScheduleWriteOutcome.Unauthorized,outcome.Outcome);
        Assert.Equal(0,guard.Attempts);
        Assert.Equal(ConnectionState.Closed,db.Database.GetDbConnection().State);
        Assert.Equal(ConnectionState.Closed,foreign.Database.GetDbConnection().State);
        Assert.Empty(db.ChangeTracker.Entries());
        Assert.Empty(foreign.ChangeTracker.Entries());
    }
}
