using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Persistence.Migrations;

[DbContext(typeof(KafeDbContext))]
[Migration("20261216131500_AddCafeOwnerEnrollmentDrafts")]
public sealed class AddCafeOwnerEnrollmentDrafts : Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        CREATE TABLE dbo.CafeOwnerEnrollmentDrafts(
            BranchId uniqueidentifier NOT NULL CONSTRAINT PK_CafeOwnerEnrollmentDrafts PRIMARY KEY REFERENCES dbo.Branches(Id),
            IssuedById uniqueidentifier NOT NULL REFERENCES dbo.AspNetUsers(Id),
            NormalizedLogin varchar(48) COLLATE Latin1_General_100_BIN2 NOT NULL UNIQUE,
            PasswordVerifier varchar(512) NOT NULL,
            CreatedUtc datetimeoffset NOT NULL,
            ExpiresUtc datetimeoffset NOT NULL,
            PasswordChangedUtc datetimeoffset NULL,
            FailureCount tinyint NOT NULL DEFAULT(0),
            RetryAfterUtc datetimeoffset NULL,
            SessionDigest binary(32) NULL,
            SessionExpiresUtc datetimeoffset NULL,
            OwnerName nvarchar(160) NULL,
            ContactPhone varchar(16) NULL,
            Description nvarchar(800) NULL,
            ProfileSavedUtc datetimeoffset NULL,
            CONSTRAINT CK_CafeOwnerEnrollment_Time CHECK(ExpiresUtc>CreatedUtc
                AND (PasswordChangedUtc IS NULL OR (PasswordChangedUtc>=CreatedUtc AND PasswordChangedUtc<=ExpiresUtc))),
            CONSTRAINT CK_CafeOwnerEnrollment_Failures CHECK(FailureCount BETWEEN 0 AND 4),
            CONSTRAINT CK_CafeOwnerEnrollment_Session CHECK(
                (SessionDigest IS NULL AND SessionExpiresUtc IS NULL) OR
                (SessionDigest IS NOT NULL AND SessionExpiresUtc IS NOT NULL AND PasswordChangedUtc IS NOT NULL)),
            CONSTRAINT CK_CafeOwnerEnrollment_Profile CHECK(
                (OwnerName IS NULL AND ContactPhone IS NULL AND Description IS NULL AND ProfileSavedUtc IS NULL) OR
                (OwnerName IS NOT NULL AND ContactPhone IS NOT NULL AND Description IS NOT NULL AND
                ProfileSavedUtc IS NOT NULL AND PasswordChangedUtc IS NOT NULL))
        );
        CREATE UNIQUE INDEX IX_CafeOwnerEnrollmentDrafts_Session ON dbo.CafeOwnerEnrollmentDrafts(SessionDigest)
            WHERE SessionDigest IS NOT NULL;
        """);
    protected override void Down(MigrationBuilder m)=>m.Sql("""
        IF EXISTS(SELECT 1 FROM dbo.CafeOwnerEnrollmentDrafts)
            THROW 51156, 'Review and archive cafe enrollment records before removing this migration.', 1;
        DROP TABLE dbo.CafeOwnerEnrollmentDrafts;
        """);
}
