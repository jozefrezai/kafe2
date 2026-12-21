using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Persistence.Migrations;

[DbContext(typeof(KafeDbContext))]
[Migration("20261220141700_AddUi13AppearanceColorOverrides")]
public sealed class AddUi13AppearanceColorOverrides : Migration
{
    protected override void Up(MigrationBuilder m)
    {
        m.Sql("""
            ALTER TABLE dbo.Ui13Appearance ADD
                [PrimaryPreset] varchar(12) COLLATE Latin1_General_100_BIN2 NOT NULL
                    CONSTRAINT DF_Ui13Appearance_PrimaryPreset DEFAULT 'base' WITH VALUES,
                [AccentPreset] varchar(12) COLLATE Latin1_General_100_BIN2 NOT NULL
                    CONSTRAINT DF_Ui13Appearance_AccentPreset DEFAULT 'base' WITH VALUES;
            """);
        const string ids = "'base','ocean','cyan','emerald','plum','amber','slate','orange','espresso','blackgold'";
        m.Sql($"""
            ALTER TABLE dbo.Ui13Appearance WITH CHECK ADD
                CONSTRAINT CK_Ui13Appearance_PrimaryPreset CHECK ([PrimaryPreset] IN ({ids})),
                CONSTRAINT CK_Ui13Appearance_AccentPreset CHECK ([AccentPreset] IN ({ids}));
            """);
    }

    protected override void Down(MigrationBuilder m) => m.Sql("""
        IF EXISTS (SELECT 1 FROM dbo.Ui13Appearance WHERE [PrimaryPreset] <> 'base' OR [AccentPreset] <> 'base')
            THROW 51023, 'Reset saved login colors before downgrading.', 1;
        ALTER TABLE dbo.Ui13Appearance DROP CONSTRAINT CK_Ui13Appearance_PrimaryPreset, CK_Ui13Appearance_AccentPreset,
            DF_Ui13Appearance_PrimaryPreset, DF_Ui13Appearance_AccentPreset;
        ALTER TABLE dbo.Ui13Appearance DROP COLUMN [PrimaryPreset], [AccentPreset];
        """);
}
