using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Persistence.Migrations;

[DbContext(typeof(KafeDbContext))]
[Migration("20261220124000_AddUi13AppearanceTypography")]
public sealed class AddUi13AppearanceTypography : Migration
{
    protected override void Up(MigrationBuilder m)
    {
        m.Sql("""
            ALTER TABLE dbo.Ui13Appearance ADD
                FontFamily varchar(12) COLLATE Latin1_General_100_BIN2 NOT NULL
                    CONSTRAINT DF_Ui13Appearance_FontFamily DEFAULT 'vazir' WITH VALUES,
                [TextSize] varchar(12) COLLATE Latin1_General_100_BIN2 NOT NULL
                    CONSTRAINT DF_Ui13Appearance_TextSize DEFAULT 'standard' WITH VALUES;
            """);
        m.Sql("""
            ALTER TABLE dbo.Ui13Appearance WITH CHECK ADD
                CONSTRAINT CK_Ui13Appearance_FontFamily CHECK (FontFamily IN ('vazir','system')),
                CONSTRAINT CK_Ui13Appearance_TextSize CHECK ([TextSize] IN ('standard','large'));
            """);
    }

    protected override void Down(MigrationBuilder m) => m.Sql("""
        IF EXISTS (SELECT 1 FROM dbo.Ui13Appearance WHERE FontFamily <> 'vazir' OR [TextSize] <> 'standard')
            THROW 51018, 'Reset saved typography before downgrading.', 1;
        ALTER TABLE dbo.Ui13Appearance DROP CONSTRAINT CK_Ui13Appearance_FontFamily, CK_Ui13Appearance_TextSize,
            DF_Ui13Appearance_FontFamily, DF_Ui13Appearance_TextSize;
        ALTER TABLE dbo.Ui13Appearance DROP COLUMN FontFamily, [TextSize];
        """);
}
