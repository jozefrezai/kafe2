using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Persistence.Migrations;

[DbContext(typeof(KafeDbContext))]
[Migration("20261222020000_AddCafeRegistrationConsents")]
public sealed class AddCafeRegistrationConsents : Migration
{
    protected override void Up(MigrationBuilder m)
    {
        m.Sql("""
            CREATE TABLE dbo.CafeRegistrationConsents (
                Id uniqueidentifier NOT NULL PRIMARY KEY,
                OwnerId uniqueidentifier NOT NULL REFERENCES dbo.AspNetUsers(Id),
                TokenDigest binary(32) NOT NULL UNIQUE,
                IssuedUtc datetimeoffset(7) NOT NULL,
                ExpiresUtc datetimeoffset(7) NOT NULL,
                RevokedUtc datetimeoffset(7) NULL,
                ClaimedById uniqueidentifier NULL REFERENCES dbo.AspNetUsers(Id),
                BranchId uniqueidentifier NULL REFERENCES dbo.Branches(Id),
                ClaimedUtc datetimeoffset(7) NULL,
                CHECK (ExpiresUtc > IssuedUtc),
                CHECK ((ClaimedById IS NULL AND BranchId IS NULL AND ClaimedUtc IS NULL)
                    OR (ClaimedById IS NOT NULL AND BranchId IS NOT NULL AND ClaimedUtc IS NOT NULL AND RevokedUtc IS NULL))
            );
            CREATE UNIQUE INDEX IX_CafeConsent_Active ON dbo.CafeRegistrationConsents(OwnerId)
                WHERE ClaimedById IS NULL AND RevokedUtc IS NULL;
            """);
    }

    protected override void Down(MigrationBuilder m) => m.Sql("""
        IF EXISTS (SELECT 1 FROM dbo.CafeRegistrationConsents WHERE ClaimedById IS NOT NULL)
            THROW 51006, 'Cannot discard claimed cafe registration consents.', 1;
        DROP TABLE dbo.CafeRegistrationConsents;
        """);
}
