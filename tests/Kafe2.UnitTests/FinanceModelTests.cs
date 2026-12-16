using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class FinanceModelTests
{
    [Fact]
    public void SchemaHasIdempotencyAndFinancialIntegrityConstraints()
    {
        var options = new DbContextOptionsBuilder<KafeDbContext>()
            .UseSqlServer("Server=localhost;Database=Kafe2_SchemaOnly;Integrated Security=true").Options;
        using var db = new KafeDbContext(options);
        var sql = db.Database.GenerateCreateScript();
        Assert.Contains("CK_Payment_Sources", sql);
        Assert.Contains("CK_LedgerEntry_AmountSide", sql);
        Assert.Contains("CK_VisitRating_Stars", sql);
        Assert.Contains("CREATE UNIQUE INDEX [IX_GatewayAttempts_ProviderCode_ProviderReference]", sql);
        Assert.Contains("CREATE UNIQUE INDEX [IX_Visits_BookingId]", sql);
        Assert.Contains("CREATE UNIQUE INDEX [IX_LedgerDocuments_EventKey]", sql);
        Assert.DoesNotContain("REFERENCES [LedgerDocuments] ([Id]) ON DELETE CASCADE", sql);
    }
}
