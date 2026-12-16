using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class OperationsModelTests
{
    [Fact]
    public void SchemaDefinesUniqueEventAndJobKeysAndLeaseConsistency()
    {
        var options = new DbContextOptionsBuilder<KafeDbContext>()
            .UseSqlServer("Server=localhost;Database=Kafe2_SchemaOnly;Integrated Security=true").Options;
        using var db = new KafeDbContext(options);
        var sql = db.Database.GenerateCreateScript();
        Assert.Contains("CREATE UNIQUE INDEX [IX_OutboxEvents_EventKey]", sql);
        Assert.Contains("PRIMARY KEY ([Consumer], [EventKey])", sql);
        Assert.Contains("CK_ScheduledJob_Lease", sql);
        Assert.Contains("CK_IntegrationRevision_LiveApproval", sql);
    }
}
