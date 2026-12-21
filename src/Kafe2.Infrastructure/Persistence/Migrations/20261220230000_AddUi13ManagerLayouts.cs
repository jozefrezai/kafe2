using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Persistence.Migrations;

[DbContext(typeof(KafeDbContext))]
[Migration("20261220230000_AddUi13ManagerLayouts")]
public sealed class AddUi13ManagerLayouts : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        CREATE TABLE dbo.Ui13ManagerLayouts (
            UserId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.AspNetUsers(Id) ON DELETE CASCADE,
            FormatVersion int NOT NULL CHECK (FormatVersion > 0),
            Items nvarchar(1024) NOT NULL CHECK (ISJSON(Items)=1),
            Stamp rowversion NOT NULL
        );
        """);

    protected override void Down(MigrationBuilder m) => m.Sql("DROP TABLE dbo.Ui13ManagerLayouts;");
}
