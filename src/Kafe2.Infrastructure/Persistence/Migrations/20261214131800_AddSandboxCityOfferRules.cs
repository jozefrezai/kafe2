using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Persistence.Migrations;
[DbContext(typeof(KafeDbContext))]
[Migration("20261214131800_AddSandboxCityOfferRules")]
public sealed class AddSandboxCityOfferRules : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        CREATE TABLE dbo.SandboxCityOfferRules (
            CityId uniqueidentifier NOT NULL REFERENCES dbo.Cities(Id),
            Revision int NOT NULL,
            MaximumPercent int NOT NULL,
            CONSTRAINT PK_SandboxCityOfferRules PRIMARY KEY (CityId, Revision),
            CONSTRAINT CK_SandboxCityOfferRules_Bounds CHECK
                (Revision > 0 AND MaximumPercent BETWEEN 10 AND 99)
        );
        """);

    protected override void Down(MigrationBuilder m) => m.Sql("""
        IF EXISTS(SELECT 1 FROM dbo.SandboxCityOfferRules)
            THROW 51138, 'Preserve discount settings and audit references before rollback.', 1;
        DROP TABLE dbo.SandboxCityOfferRules;
        """);
}
