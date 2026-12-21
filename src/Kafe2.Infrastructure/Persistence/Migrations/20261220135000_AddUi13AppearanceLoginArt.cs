using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Persistence.Migrations;

[DbContext(typeof(KafeDbContext))]
[Migration("20261220135000_AddUi13AppearanceLoginArt")]
public sealed class AddUi13AppearanceLoginArt : Migration
{
    protected override void Up(MigrationBuilder m)
    {
        m.Sql("""
            ALTER TABLE dbo.Ui13Appearance ADD [ArtPreset] varchar(12) COLLATE Latin1_General_100_BIN2 NOT NULL
                CONSTRAINT DF_Ui13Appearance_ArtPreset DEFAULT 'none' WITH VALUES;
            """);
        m.Sql("""
            ALTER TABLE dbo.Ui13Appearance WITH CHECK ADD CONSTRAINT CK_Ui13Appearance_ArtPreset
                CHECK ([ArtPreset] IN ('none','coast','coffee'));
            """);
    }

    protected override void Down(MigrationBuilder m) => m.Sql("""
        IF EXISTS (SELECT 1 FROM dbo.Ui13Appearance WHERE [ArtPreset] <> 'none')
            THROW 51021, 'Reset saved login art before downgrading.', 1;
        ALTER TABLE dbo.Ui13Appearance DROP CONSTRAINT CK_Ui13Appearance_ArtPreset, DF_Ui13Appearance_ArtPreset;
        ALTER TABLE dbo.Ui13Appearance DROP COLUMN [ArtPreset];
        """);
}
