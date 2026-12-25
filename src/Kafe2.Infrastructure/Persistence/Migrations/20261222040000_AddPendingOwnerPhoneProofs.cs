using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Persistence.Migrations;

[DbContext(typeof(KafeDbContext))]
[Migration("20261222040000_AddPendingOwnerPhoneProofs")]
public sealed class AddPendingOwnerPhoneProofs : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        CREATE UNIQUE INDEX UX_OwnerEnrollmentOtpBinding_ChallengeBranch
            ON dbo.OwnerEnrollmentOtpBindings(ChallengeId,BranchId);
        CREATE TABLE dbo.PendingOwnerPhoneProofs(
            ChallengeId uniqueidentifier NOT NULL CONSTRAINT PK_PendingOwnerPhoneProofs PRIMARY KEY,
            BranchId uniqueidentifier NOT NULL,
            OwnerId uniqueidentifier NOT NULL REFERENCES dbo.AspNetUsers(Id),
            InvitationSessionDigest binary(32) NOT NULL,
            VerifiedUtc datetimeoffset(7) NOT NULL,
            PairingEnrollmentId uniqueidentifier NULL,
            PairedUtc datetimeoffset(7) NULL,
            CONSTRAINT FK_PendingOwnerPhoneProof_ChallengeBranch FOREIGN KEY(ChallengeId,BranchId)
                REFERENCES dbo.OwnerEnrollmentOtpBindings(ChallengeId,BranchId),
            CONSTRAINT CK_PendingOwnerPhoneProof_Pairing CHECK(
                (PairingEnrollmentId IS NULL AND PairedUtc IS NULL) OR
                (PairingEnrollmentId IS NOT NULL AND PairedUtc IS NOT NULL AND PairedUtc>=VerifiedUtc))
        );
        CREATE UNIQUE INDEX UX_PendingOwnerPhoneProof_Pairing ON dbo.PendingOwnerPhoneProofs(PairingEnrollmentId)
            WHERE PairingEnrollmentId IS NOT NULL;
        """);

    protected override void Down(MigrationBuilder m) => m.Sql("""
        IF EXISTS(SELECT 1 FROM dbo.PendingOwnerPhoneProofs)
            THROW 51158,'Preserve pending owner identity proof history before rollback.',1;
        DROP TABLE dbo.PendingOwnerPhoneProofs;
        DROP INDEX UX_OwnerEnrollmentOtpBinding_ChallengeBranch ON dbo.OwnerEnrollmentOtpBindings;
        """);
}
