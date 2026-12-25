using Kafe2.Application.Auth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class PendingOwnerPhoneTests
{
    private sealed class NoDelivery:ICustomerCodeSender
    {
        public Task SendAsync(Guid deliveryId,string destination,string code,CancellationToken ct)
            => throw new InvalidOperationException("Invalid input must never reach delivery.");
    }
    [Fact]
    public async Task MalformedSessionOrPhoneOrOtpRejectBeforeDatabase()
    {
        await using var db=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>()
            .UseSqlServer("Server=offline.invalid;Database=Offline;Integrated Security=true").Options);
        var writer=new PendingOwnerPhoneWriter(db,TimeProvider.System,new CustomerOtpCodes(db,TimeProvider.System,new NoDelivery(),new byte[32]));
        Assert.Equal(PendingOwnerPhoneOutcome.Unauthorized,(await writer.IssueAsync(null,"09120000000")).Outcome);
        Assert.Equal(PendingOwnerPhoneOutcome.Invalid,(await writer.IssueAsync(new string('A',64),"not-a-phone")).Outcome);
        Assert.Equal(PendingOwnerPhoneOutcome.Unauthorized,(await writer.VerifyAsync("bad","09120000000",Guid.NewGuid(),"123456")).Outcome);
        Assert.Equal(PendingOwnerPhoneOutcome.Invalid,(await writer.VerifyAsync(new string('A',64),"+989120000000",Guid.Empty,"123456")).Outcome);
        Assert.Equal(PendingOwnerPhoneOutcome.Invalid,(await writer.VerifyAsync(new string('A',64),"+989120000000",Guid.NewGuid(),"wrong")).Outcome);
    }
}
