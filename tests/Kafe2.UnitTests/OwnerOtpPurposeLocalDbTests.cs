using System.Collections.Concurrent;
using System.Security.Cryptography;
using Kafe2.Application.Auth;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class OwnerOtpPurposeLocalDbTests
{
    private sealed class FakeSender:ICustomerCodeSender
    {
        public ConcurrentDictionary<Guid,string> Capture { get; }=new();
        public Task SendAsync(Guid deliveryId,string destination,string code,CancellationToken ct)
        { Capture.TryAdd(deliveryId,code);return Task.CompletedTask; }
    }
    [LocalDbFact]
    public async Task OwnerAndCustomerProofsCannotCrossPurposeAndShareDeliveryRateLimit()
    {
        const string mobile="+15550100901",otherMobile="+15550100902";
        if(!OperatingSystem.IsWindows())throw new InvalidOperationException("Requires disposable Windows LocalDB.");
        var name="Kafe2_Test_Phase01_"+Guid.NewGuid().ToString("N")[..12];
        var connection=$@"Server=(localdb)\MSSQLLocalDB;Database={name};Integrated Security=true;Connect Timeout=10";
        KafeDbContext Context()=>new(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(connection).Options);
        await using var seed=Context();Assert.False(await seed.Database.CanConnectAsync());
        try{
            await seed.Database.MigrateAsync();
            var owner=new KafeUser{Id=Guid.NewGuid()};
            var city=new City{Id=Guid.NewGuid(),Name="Synthetic OTP city"};
            var business=new Business{Id=Guid.NewGuid(),OwnerId=owner.Id,Type=VenueType.Cafe};
            var branch=new Branch{Id=Guid.NewGuid(),BusinessId=business.Id,CityId=city.Id,Name="Synthetic branch"};
            var other=new Branch{Id=Guid.NewGuid(),BusinessId=business.Id,CityId=city.Id,Name="Synthetic other branch"};
            seed.AddRange(owner,city,business,branch,other);await seed.SaveChangesAsync();
            var sender=new FakeSender();var key=RandomNumberGenerator.GetBytes(32);
            var clock=new Phase02SqlFixture.FixedClock(Phase02SqlFixture.Noon);
            async Task<CustomerCodeIssue> Issue(string phone,Guid? b){
                await using var db=Context();var codes=new CustomerOtpCodes(db,clock,sender,key);
                return b is Guid id?await codes.IssueForOwnerEnrollmentAsync(id,phone):await codes.IssueAsync(phone);
            }
            async Task<VerifiedMobile> Verify(Guid challenge,string phone,string code,Guid? b){
                await using var db=Context();var codes=new CustomerOtpCodes(db,clock,sender,key);
                return b is Guid id?await codes.VerifyForOwnerEnrollmentAsync(id,challenge,phone,code):
                    await codes.VerifyAsync(challenge,phone,code);
            }
            var ownerIssue=await Issue(mobile,branch.Id);
            Assert.Equal(CustomerCodeSendOutcome.Sent,ownerIssue.Outcome);
            var challenge=ownerIssue.ChallengeId!.Value;var otp=sender.Capture[challenge];
            Assert.Equal(CustomerCodeSendOutcome.Throttled,(await Issue(mobile,null)).Outcome);
            for(var i=0;i<6;i++){
                Assert.Equal(CustomerCodeVerifyOutcome.Invalid,(await Verify(challenge,mobile,otp,null)).Outcome);
                Assert.Equal(CustomerCodeVerifyOutcome.Invalid,(await Verify(challenge,mobile,otp,other.Id)).Outcome);
            }
            // Cross-purpose guesses must not burn attempts for the legitimate owner.
            Assert.Equal(CustomerCodeVerifyOutcome.Verified,(await Verify(challenge,mobile,otp,branch.Id)).Outcome);
            Assert.Equal(CustomerCodeVerifyOutcome.Invalid,(await Verify(challenge,mobile,otp,branch.Id)).Outcome);
            var customerIssue=await Issue(otherMobile,null);
            Assert.Equal(CustomerCodeSendOutcome.Sent,customerIssue.Outcome);
            var id=customerIssue.ChallengeId!.Value;var customerOtp=sender.Capture[id];
            Assert.Equal(CustomerCodeSendOutcome.Throttled,(await Issue(otherMobile,branch.Id)).Outcome);
            Assert.Equal(CustomerCodeVerifyOutcome.Invalid,(await Verify(id,otherMobile,customerOtp,branch.Id)).Outcome);
            Assert.Equal(CustomerCodeVerifyOutcome.Verified,(await Verify(id,otherMobile,customerOtp,null)).Outcome);
            Assert.Equal(2,sender.Capture.Count);
        }
        finally{await seed.Database.EnsureDeletedAsync();}
    }
}
