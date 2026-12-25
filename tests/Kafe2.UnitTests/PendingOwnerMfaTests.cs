using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class PendingOwnerMfaTests
{
    private static KafeDbContext Context()=>new(new DbContextOptionsBuilder<KafeDbContext>()
        .UseSqlServer("Server=offline.invalid;Database=Offline;Integrated Security=true").Options);
    [Fact]
    public void MigrationPreservesExactBranchAndOneTimePairingProof()
    {
        using var db=Context();
        const string previous="20261222030000_AddOwnerEnrollmentOtpBindings";
        const string current="20261222040000_AddPendingOwnerPhoneProofs";
        var migrator=db.GetService<IMigrator>();
        var up=migrator.GenerateScript(previous,current);
        Assert.Contains("FOREIGN KEY(ChallengeId,BranchId)",up);
        Assert.Contains("REFERENCES dbo.OwnerEnrollmentOtpBindings(ChallengeId,BranchId)",up);
        Assert.Contains("InvitationSessionDigest binary(32) NOT NULL",up);
        Assert.Contains("WHERE PairingEnrollmentId IS NOT NULL",up);
        Assert.Contains("Preserve pending owner identity proof history before rollback",migrator.GenerateScript(current,previous));
    }
    [Fact]
    public async Task InvalidInputAndMissingExplicitAcceptanceCannotReachDatabase()
    {
        await using var db=Context();var writer=new PendingOwnerMfaWriter(db,TimeProvider.System,new EphemeralDataProtectionProvider(),new PasswordHasher<KafeUser>());
        var token=new string('A',64);var id=Guid.NewGuid();
        Assert.Equal(PendingOwnerMfaOutcome.Unauthorized,(await writer.BeginAsync(null,id)).Outcome);
        Assert.Equal(PendingOwnerMfaOutcome.Invalid,(await writer.BeginAsync(token,Guid.Empty)).Outcome);
        Assert.Equal(PendingOwnerMfaOutcome.Invalid,(await writer.CompleteAsync(token,id,"owner-test","Synthetic-Password","123456",false)).Outcome);
        Assert.Equal(PendingOwnerMfaOutcome.Invalid,(await writer.CompleteAsync(token,id,"x","Synthetic-Password","123456",true)).Outcome);
        Assert.Equal(PendingOwnerMfaOutcome.Invalid,(await writer.CompleteAsync(token,id,"owner-test","Synthetic-Password","bad",true)).Outcome);
        var result=new PendingOwnerMfaResult(PendingOwnerMfaOutcome.Begun,id,"SYNTHETICPAIRINGKEY");
        Assert.DoesNotContain(result.PairingKey!,result.ToString());
    }
}
