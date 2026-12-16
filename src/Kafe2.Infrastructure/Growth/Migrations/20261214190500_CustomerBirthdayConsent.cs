using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Growth.Migrations;

[DbContext(typeof(KafeGrowthDbContext))]
[Migration("20261214190500_CustomerBirthdayConsent")]
public sealed class CustomerBirthdayConsent : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)=>migrationBuilder.Sql("""
        CREATE TABLE v2.CustomerBirthdayConsent(
          CustomerId uniqueidentifier NOT NULL CONSTRAINT PK_V2_CustomerBirthdayConsent PRIMARY KEY,
          ProtectedMonthDay varbinary(1024) NOT NULL,
          ConsentRevision int NOT NULL,
          SavedUtc datetimeoffset NOT NULL,
          CONSTRAINT FK_V2_CustomerBirthday_Identity FOREIGN KEY (CustomerId) REFERENCES dbo.AspNetUsers(Id),
          CONSTRAINT CK_V2_CustomerBirthday_Minimal CHECK (ConsentRevision>0 AND DATALENGTH(ProtectedMonthDay) BETWEEN 20 AND 1024)
        );
        """);
    protected override void Down(MigrationBuilder migrationBuilder)=>migrationBuilder.Sql("DROP TABLE v2.CustomerBirthdayConsent;");
}

