using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Persistence.Migrations;

[DbContext(typeof(KafeDbContext))]
[Migration("20261222030000_AddOwnerEnrollmentOtpBindings")]
public sealed class AddOwnerEnrollmentOtpBindings : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        CREATE TABLE dbo.OwnerEnrollmentOtpBindings(
            ChallengeId uniqueidentifier NOT NULL CONSTRAINT PK_OwnerEnrollmentOtpBindings PRIMARY KEY
                REFERENCES dbo.CustomerOtpChallenges(Id),
            BranchId uniqueidentifier NOT NULL REFERENCES dbo.Branches(Id)
        );
        CREATE INDEX IX_OwnerEnrollmentOtpBindings_Branch ON dbo.OwnerEnrollmentOtpBindings(BranchId);
        """);

    protected override void Down(MigrationBuilder m) => m.Sql("""
        IF EXISTS(SELECT 1 FROM dbo.OwnerEnrollmentOtpBindings)
            THROW 51157,'Preserve owner enrollment OTP purpose before rollback.',1;
        DROP TABLE dbo.OwnerEnrollmentOtpBindings;
        """);
}
