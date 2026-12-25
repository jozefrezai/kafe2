using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class InitialCheckoutEvidenceTests
{
    private static (Purchase order, PurchasePayment payment) Fixture()
    {
        var order = new Purchase { Id = Guid.NewGuid(), BookingId = Guid.NewGuid(), PayerId = Guid.NewGuid(),
            DiscountBasisPoints = 10_000, NominalRial = 100_000, PayableRial = 0 };
        return (order, new PurchasePayment { Id = Guid.NewGuid(), PurchaseId = order.Id,
            RequestedById = order.PayerId, DiscountBasisPoints = 10_000, NominalRial = 100_000,
            TotalRial = 0, GatewayRial = 0, WalletRial = 0, State = PaymentState.Received });
    }

    [Fact]
    public void AuthenticFullDiscountIsAnExactZeroDueShape()
    {
        var (order, payment) = Fixture();
        Assert.True(InitialCheckoutEvidence.IsExactZeroDue(order, payment));
    }

    [Fact]
    public void NoValueProofCannotReplaceFinancialEvidence()
    {
        var changes = new Action<Purchase, PurchasePayment>[] {
            (o,p) => o.NominalRial = 0, (o,p) => o.PayableRial = 1,
            (o,p) => o.DiscountBasisPoints = 9999, (o,p) => p.DiscountBasisPoints = 9999,
            (o,p) => p.TotalRial = 1, (o,p) => p.GatewayRial = 1, (o,p) => p.WalletRial = 1,
            (o,p) => p.State = PaymentState.Created, (o,p) => p.IsOnsiteIncrease = true,
            (o,p) => p.PurchaseId = Guid.NewGuid(), (o,p) => p.RequestedById = Guid.NewGuid(),
            (o,p) => p.NominalRial = 99_999, (o,p) => p.Id = Guid.Empty,
            (o,p) => o.BookingId = Guid.Empty
        };
        foreach (var alter in changes)
        {
            var (order, payment) = Fixture();
            alter(order, payment);
            Assert.False(InitialCheckoutEvidence.IsExactZeroDue(order, payment));
        }
    }

    [Fact]
    public void MigrationSeparatesProofFromLedgerAndPreservesHistoryOffline()
    {
        using var db = new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>()
            .UseSqlServer("Server=offline.invalid;Database=Offline;Integrated Security=true").Options);
        const string previous = "20261222000000_AddGlobalOfferFloorRevisions";
        const string current = "20261222010000_AddZeroDueCheckoutProofs";
        var migrator = db.GetService<IMigrator>();
        var up = migrator.GenerateScript(previous, current);
        Assert.Contains("CREATE TABLE dbo.ZeroDueCheckoutProofs", up);
        Assert.Contains("REFERENCES dbo.PurchasePayments", up);
        Assert.Contains("INSTEAD OF UPDATE, DELETE", up);
        Assert.DoesNotContain("LedgerEntries", up);
        Assert.Contains("Cannot discard zero-due checkout history", migrator.GenerateScript(current, previous));
    }
}
