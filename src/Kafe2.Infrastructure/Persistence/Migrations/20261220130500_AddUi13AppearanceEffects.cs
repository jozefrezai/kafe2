using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Persistence.Migrations;

[DbContext(typeof(KafeDbContext))]
[Migration("20261220130500_AddUi13AppearanceEffects")]
public sealed class AddUi13AppearanceEffects : Migration
{
    protected override void Up(MigrationBuilder m)
    {
        m.Sql("""
            ALTER TABLE dbo.Ui13Appearance ADD [Effects] varchar(12) COLLATE Latin1_General_100_BIN2 NOT NULL
                CONSTRAINT DF_Ui13Appearance_Effects DEFAULT 'none' WITH VALUES;
            """);
        m.Sql("""
            ALTER TABLE dbo.Ui13Appearance WITH CHECK ADD CONSTRAINT CK_Ui13Appearance_Effects
                CHECK ([Effects] IN ('none','motion','glass','both'));
            """);
    }

    protected override void Down(MigrationBuilder m) => m.Sql("""
        IF EXISTS (SELECT 1 FROM dbo.Ui13Appearance WHERE [Effects] <> 'none')
            THROW 51019, 'Reset saved visual effects before downgrading.', 1;
        ALTER TABLE dbo.Ui13Appearance DROP CONSTRAINT CK_Ui13Appearance_Effects, DF_Ui13Appearance_Effects;
        ALTER TABLE dbo.Ui13Appearance DROP COLUMN [Effects];
        """);
}
