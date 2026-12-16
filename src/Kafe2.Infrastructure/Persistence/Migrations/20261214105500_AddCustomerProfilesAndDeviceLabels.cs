using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Persistence.Migrations;
[DbContext(typeof(KafeDbContext))]
[Migration("20261214105500_AddCustomerProfilesAndDeviceLabels")]
public sealed class AddCustomerProfilesAndDeviceLabels : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        CREATE TABLE dbo.CustomerProfileNames (
            UserId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.AspNetUsers(Id),
            DisplayName nvarchar(80) NOT NULL,
            UpdatedUtc datetimeoffset(7) NOT NULL
        );
        CREATE TABLE dbo.CustomerSessionLabels (
            SessionId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.CustomerSessions(Id),
            Label nvarchar(80) NOT NULL
        );
        """);

    protected override void Down(MigrationBuilder m) => m.Sql("""
        IF EXISTS(SELECT 1 FROM dbo.CustomerProfileNames) OR EXISTS(SELECT 1 FROM dbo.CustomerSessionLabels)
            THROW 51137, 'Preserve customer profile and session labels before rollback.', 1;
        DROP TABLE dbo.CustomerSessionLabels;
        DROP TABLE dbo.CustomerProfileNames;
        """);
}