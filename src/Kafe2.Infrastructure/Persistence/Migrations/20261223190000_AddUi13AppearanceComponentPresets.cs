using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Persistence.Migrations;

[DbContext(typeof(KafeDbContext))]
[Migration("20261223190000_AddUi13AppearanceComponentPresets")]
public sealed class AddUi13AppearanceComponentPresets : Migration
{
    protected override void Up(MigrationBuilder m)
    {
        m.Sql("""
            ALTER TABLE dbo.Ui13Appearance ADD
              MenuPreset varchar(12) COLLATE Latin1_General_100_BIN2 NOT NULL
                  CONSTRAINT DF_Ui13Appearance_MenuPreset DEFAULT 'base' WITH VALUES,
              CardPreset varchar(12) COLLATE Latin1_General_100_BIN2 NOT NULL
                  CONSTRAINT DF_Ui13Appearance_CardPreset DEFAULT 'base' WITH VALUES,
              ChartPreset varchar(12) COLLATE Latin1_General_100_BIN2 NOT NULL
                  CONSTRAINT DF_Ui13Appearance_ChartPreset DEFAULT 'base' WITH VALUES;
            """);
        foreach (var column in new[] {"MenuPreset","CardPreset","ChartPreset"})
            m.Sql($"""
                ALTER TABLE dbo.Ui13Appearance WITH CHECK ADD
                CONSTRAINT CK_Ui13Appearance_{column} CHECK (
                  {column} IN ('base','ocean','cyan','emerald','plum','amber','slate','orange','espresso','blackgold')
                  AND DATALENGTH({column})=LEN({column}))
                """);
    }
    protected override void Down(MigrationBuilder m) => m.Sql("""
        IF EXISTS (SELECT 1 FROM dbo.Ui13Appearance WHERE MenuPreset<>'base' OR CardPreset<>'base' OR ChartPreset<>'base')
            THROW 51023, 'Reset saved component colors before downgrading.', 1;
        ALTER TABLE dbo.Ui13Appearance DROP CONSTRAINT CK_Ui13Appearance_MenuPreset,CK_Ui13Appearance_CardPreset,CK_Ui13Appearance_ChartPreset,
            DF_Ui13Appearance_MenuPreset,DF_Ui13Appearance_CardPreset,DF_Ui13Appearance_ChartPreset;
        ALTER TABLE dbo.Ui13Appearance DROP COLUMN MenuPreset,CardPreset,ChartPreset;
        """);
}
