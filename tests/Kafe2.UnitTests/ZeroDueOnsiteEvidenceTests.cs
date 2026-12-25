using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class ZeroDueOnsiteEvidenceTests
{
    [Fact]
    public void OnsiteProofRequiresExactFreeBaselineAndReceivedFreeExtra()
    {
        var order=new Purchase{Id=Guid.NewGuid(),BookingId=Guid.NewGuid(),PayerId=Guid.NewGuid(),NominalRial=1000,
            PayableRial=0,DiscountBasisPoints=10000};
        var extra=new PurchasePayment{Id=Guid.NewGuid(),PurchaseId=order.Id,RequestedById=order.PayerId,IsOnsiteIncrease=true,
            State=PaymentState.Received,NominalRial=500,DiscountBasisPoints=10000};
        Assert.True(ZeroDueOnsiteEvidence.IsExact(order,extra));
        extra.GatewayRial=1;Assert.False(ZeroDueOnsiteEvidence.IsExact(order,extra));extra.GatewayRial=0;
        extra.IsOnsiteIncrease=false;Assert.False(ZeroDueOnsiteEvidence.IsExact(order,extra));extra.IsOnsiteIncrease=true;
        extra.DiscountBasisPoints=9999;Assert.False(ZeroDueOnsiteEvidence.IsExact(order,extra));extra.DiscountBasisPoints=10000;
        order.PayableRial=1;Assert.False(ZeroDueOnsiteEvidence.IsExact(order,extra));order.PayableRial=0;
        extra.State=PaymentState.Verifying;Assert.False(ZeroDueOnsiteEvidence.IsExact(order,extra));
    }

    [Fact]
    public void MigrationHasPaymentBoundAppendOnlyNonfinancialProof()
    {
        using var db=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer("Server=offline.invalid;Database=Offline;Integrated Security=true").Options);
        const string previous="20261222040000_AddPendingOwnerPhoneProofs",current="20261222050000_AddZeroDueOnsiteProofs";
        var m=db.GetService<IMigrator>();var up=m.GenerateScript(previous,current);
        Assert.Contains("PRIMARY KEY REFERENCES dbo.PurchasePayments(Id)",up);
        Assert.Contains("INSTEAD OF UPDATE, DELETE",up);
        Assert.Contains("Preserve zero-due onsite history before rollback",m.GenerateScript(current,previous));
    }
}
