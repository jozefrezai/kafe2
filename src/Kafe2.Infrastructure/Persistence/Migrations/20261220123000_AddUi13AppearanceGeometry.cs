using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Persistence.Migrations;

[DbContext(typeof(KafeDbContext))]
[Migration("20261220123000_AddUi13AppearanceGeometry")]
public sealed class AddUi13AppearanceGeometry : Migration
{
    protected override void Up(MigrationBuilder m)
    {
        m.Sql("""
            ALTER TABLE dbo.Ui13Appearance ADD Geometry varchar(12) COLLATE Latin1_General_100_BIN2 NOT NULL
                CONSTRAINT DF_Ui13Appearance_Geometry DEFAULT 'standard' WITH VALUES;
            """);
        m.Sql("""
            ALTER TABLE dbo.Ui13Appearance WITH CHECK ADD CONSTRAINT CK_Ui13Appearance_Geometry
                CHECK (Geometry IN ('standard','soft','flat'));
            """);
    }

    protected override void Down(MigrationBuilder m) => m.Sql("""
        IF EXISTS (SELECT 1 FROM dbo.Ui13Appearance WHERE Geometry <> 'standard')
            THROW 51017, 'Reset saved geometry before downgrading.', 1;
        ALTER TABLE dbo.Ui13Appearance DROP CONSTRAINT CK_Ui13Appearance_Geometry, DF_Ui13Appearance_Geometry;
        ALTER TABLE dbo.Ui13Appearance DROP COLUMN Geometry;
        """);
}
