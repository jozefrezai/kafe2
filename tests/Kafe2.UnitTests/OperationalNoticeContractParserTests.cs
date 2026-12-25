using System.Text.Json;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Xunit;
namespace Kafe2.UnitTests;
public sealed class OperationalNoticeContractParserTests
{
    [Fact]
    public void ExactSixProducerShapesIncludingZeroDueTerminalAreAccepted()
    {
        var purchase=Guid.NewGuid();var booking=Guid.NewGuid();var invoice=Guid.NewGuid();var payment=Guid.NewGuid();var doc=Guid.NewGuid();
        OutboxEvent E(string kind,string key,object value,int version=1)=>new(){ContractName=kind,EventKey=key,ContractVersion=version,PayloadJson=JsonSerializer.Serialize(value)};
        foreach(var kind in new[]{"invoice-issued","invoice-reminder","invoice-accepted"}){
            var item=OperationalNotices.ParseContract(E(kind,$"{kind}:{invoice:N}",new{PurchaseId=purchase,InvoiceId=invoice}));
            Assert.NotNull(item);Assert.Equal(purchase,item.PurchaseId);Assert.Equal(invoice,item.InvoiceId);
        }
        var funded=OperationalNotices.ParseContract(E("booking-funded",$"booking-funded:{payment:N}",new{PaymentId=payment,BookingId=booking,DocumentId=doc}));
        Assert.NotNull(funded);Assert.Null(funded.PurchaseId);Assert.Equal(booking,funded.BookingId);Assert.Equal(doc,funded.DocumentId);
        var increase=OperationalNotices.ParseContract(E("onsite-increase-funded",$"onsite-increase-funded:{payment:N}",new{PaymentId=payment,PurchaseId=purchase,TotalRial=1000L}));
        Assert.NotNull(increase);Assert.Null(increase.DocumentId);Assert.Equal(1000L,increase.TotalRial);
        foreach(var kind in Enum.GetValues<ReservationTerminalKind>()){
            Assert.NotNull(OperationalNotices.ParseContract(E("reservation-terminal",$"reservation-terminal:{(int)kind}:{booking:N}",new{BookingId=booking,PurchaseId=purchase,Kind=kind,WalletRial=1L,RetainedRial=2L})));
            Assert.NotNull(OperationalNotices.ParseContract(E("reservation-terminal",$"reservation-zero-due-terminal:{(int)kind}:{booking:N}",new{BookingId=booking,PurchaseId=purchase,Kind=kind,WalletRial=0L,RetainedRial=0L,ZeroDueClaim=true})));
        }
        Assert.Null(OperationalNotices.ParseContract(E("invoice-issued",$"invoice-issued:{invoice:N}",new{PurchaseId=purchase,InvoiceId=invoice},2)));
        Assert.Null(OperationalNotices.ParseContract(E("invoice-issued",$"invoice-issued:{invoice:N}",new{PurchaseId=purchase,InvoiceId=invoice,Unexpected=true})));
        Assert.Null(OperationalNotices.ParseContract(E("onsite-increase-funded",$"onsite-increase-funded:{payment:N}",new{PaymentId=payment,PurchaseId=purchase,TotalRial=1000L,DocumentId=doc})));
    }
}
