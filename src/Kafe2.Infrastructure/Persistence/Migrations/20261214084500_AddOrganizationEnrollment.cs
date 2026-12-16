using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Persistence.Migrations;
[DbContext(typeof(KafeDbContext))]
[Migration("20261214084500_AddOrganizationEnrollment")]
public sealed class AddOrganizationEnrollment : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
      CREATE TABLE dbo.OrganizationEnrollment(
        UserId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.AspNetUsers(Id),
        EnrollmentId uniqueidentifier NOT NULL UNIQUE,
        ProtectedSecret varbinary(512) NOT NULL,
        IssuedUtc datetimeoffset NOT NULL, ExpiresUtc datetimeoffset NOT NULL,
        AttemptsRemaining int NOT NULL CHECK(AttemptsRemaining BETWEEN 0 AND 5),
        ConsumedUtc datetimeoffset NULL,
        CONSTRAINT CK_OrgEnrollment_Time CHECK(ExpiresUtc>IssuedUtc)
      );
      """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
      IF EXISTS(SELECT TOP 1 1 FROM dbo.OrganizationEnrollment)
        THROW 51128, 'Keep organization enrollment audit history until securely archived.', 1;
      DROP TABLE dbo.OrganizationEnrollment;
      """);
}
