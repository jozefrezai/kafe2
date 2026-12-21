using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Persistence.Migrations;

[DbContext(typeof(KafeDbContext))]
[Migration("20261220081000_AddUi13Readability")]
public sealed class AddUi13Readability : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        ALTER TABLE dbo.Ui13Appearance ADD Readability varchar(12) COLLATE Latin1_General_100_BIN2
            NOT NULL CONSTRAINT DF_Ui13Appearance_Readability DEFAULT ('standard'),
            CONSTRAINT CK_Ui13Appearance_Readability CHECK (Readability IN ('standard','spacious'));
        """);

    protected override void Down(MigrationBuilder m) => m.Sql("""
        IF EXISTS (SELECT 1 FROM dbo.Ui13Appearance WHERE Readability <> 'standard')
            THROW 51015, 'Reset saved readability before downgrading.', 1;
        ALTER TABLE dbo.Ui13Appearance DROP CONSTRAINT CK_Ui13Appearance_Readability, DF_Ui13Appearance_Readability;
        ALTER TABLE dbo.Ui13Appearance DROP COLUMN Readability;
        """);
}
