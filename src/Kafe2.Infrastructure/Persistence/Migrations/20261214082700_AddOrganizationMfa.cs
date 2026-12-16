using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Persistence.Migrations;
[DbContext(typeof(KafeDbContext))]
[Migration("20261214082700_AddOrganizationMfa")]
public sealed class AddOrganizationMfa : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
      CREATE TABLE dbo.OrganizationMfa(
        UserId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.AspNetUsers(Id),
        ProtectedSecret varbinary(512) NOT NULL,
        LastCounter bigint NOT NULL CHECK(LastCounter>=-1),
        FailedCount int NOT NULL CHECK(FailedCount BETWEEN 0 AND 5),
        LockedUntilUtc datetimeoffset NULL
      );
      CREATE TABLE dbo.OrganizationSessions(
        Id uniqueidentifier NOT NULL PRIMARY KEY,
        UserId uniqueidentifier NOT NULL REFERENCES dbo.OrganizationMfa(UserId),
        TokenHash char(64) NOT NULL UNIQUE,
        SecurityStamp nvarchar(450) NOT NULL,
        IssuedUtc datetimeoffset NOT NULL, ExpiresUtc datetimeoffset NOT NULL, RevokedUtc datetimeoffset NULL,
        CONSTRAINT CK_OrganizationSessions_Time CHECK(ExpiresUtc>IssuedUtc)
      );
      """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
      IF EXISTS(SELECT TOP 1 1 FROM dbo.OrganizationMfa)
        THROW 51126, 'Disable sessions and preserve MFA enrollment before rollback.', 1;
      DROP TABLE dbo.OrganizationSessions;
      DROP TABLE dbo.OrganizationMfa;
      """);
}
