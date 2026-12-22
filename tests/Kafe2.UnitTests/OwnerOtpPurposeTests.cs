using Kafe2.Application.Auth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class OwnerOtpPurposeTests
{
    private sealed class NoDelivery:ICustomerCodeSender
    {
        public Task SendAsync(Guid deliveryId,string destination,string code,CancellationToken ct)
            => throw new InvalidOperationException("Invalid input must never reach delivery.");
    }
    private static KafeDbContext Context()=>new(new DbContextOptionsBuilder<KafeDbContext>()
        .UseSqlServer("Server=offline.invalid;Database=Offline;Integrated Security=true").Options);

    [Fact]
    public void MigrationBindsEachOwnerChallengeToOneExactBranchAndPreservesHistory()
    {
        using var db=Context();
        const string previous="20261222020000_AddCafeRegistrationConsents";
        const string current="20261222030000_AddOwnerEnrollmentOtpBindings";
        var migrator=db.GetService<IMigrator>();
        var up=migrator.GenerateScript(previous,current);
        Assert.Contains("ChallengeId uniqueidentifier NOT NULL CONSTRAINT PK_OwnerEnrollmentOtpBindings PRIMARY KEY",up);
        Assert.Contains("REFERENCES dbo.CustomerOtpChallenges(Id)",up);
        Assert.Contains("BranchId uniqueidentifier NOT NULL REFERENCES dbo.Branches(Id)",up);
        Assert.DoesNotContain("PhoneNumber",up);
        Assert.Contains("Preserve owner enrollment OTP purpose before rollback",migrator.GenerateScript(current,previous));
    }
    [Fact]
    public async Task EmptyBranchAndInvalidMobileOrCodeFailBeforeDatabaseAndDelivery()
    {
        await using var db=Context();
        var codes=new CustomerOtpCodes(db,TimeProvider.System,new NoDelivery(),new byte[32]);
        Assert.Equal(CustomerCodeSendOutcome.Invalid,(await codes.IssueForOwnerEnrollmentAsync(Guid.Empty,"+15550100900")).Outcome);
        Assert.Equal(CustomerCodeSendOutcome.Invalid,(await codes.IssueForOwnerEnrollmentAsync(Guid.NewGuid(),"bad")).Outcome);
        Assert.Equal(CustomerCodeVerifyOutcome.Invalid,(await codes.VerifyForOwnerEnrollmentAsync(Guid.Empty,Guid.NewGuid(),"+15550100900","123456")).Outcome);
        Assert.Equal(CustomerCodeVerifyOutcome.Invalid,(await codes.VerifyForOwnerEnrollmentAsync(Guid.NewGuid(),Guid.NewGuid(),"+15550100900","bad")).Outcome);
    }
}
