using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Persistence.Migrations;

[DbContext(typeof(KafeDbContext))]
[Migration("20261220140900_AddUi13AppearanceTabIcon")]
public sealed class AddUi13AppearanceTabIcon : Migration
{
    protected override void Up(MigrationBuilder m)
    {
        m.Sql("""
            ALTER TABLE dbo.Ui13Appearance ADD [TabIconPreset] varchar(12) COLLATE Latin1_General_100_BIN2 NOT NULL
                CONSTRAINT DF_Ui13Appearance_TabIconPreset DEFAULT 'standard' WITH VALUES;
            """);
        m.Sql("""
            ALTER TABLE dbo.Ui13Appearance WITH CHECK ADD CONSTRAINT CK_Ui13Appearance_TabIconPreset
                CHECK ([TabIconPreset] IN ('standard','cup'));
            """);
    }

    protected override void Down(MigrationBuilder m) => m.Sql("""
        IF EXISTS (SELECT 1 FROM dbo.Ui13Appearance WHERE [TabIconPreset] <> 'standard')
            THROW 51022, 'Reset saved login tab icons before downgrading.', 1;
        ALTER TABLE dbo.Ui13Appearance DROP CONSTRAINT CK_Ui13Appearance_TabIconPreset, DF_Ui13Appearance_TabIconPreset;
        ALTER TABLE dbo.Ui13Appearance DROP COLUMN [TabIconPreset];
        """);
}
