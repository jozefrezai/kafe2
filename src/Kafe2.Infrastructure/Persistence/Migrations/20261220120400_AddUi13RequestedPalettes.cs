using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Persistence.Migrations;

[DbContext(typeof(KafeDbContext))]
[Migration("20261220120400_AddUi13RequestedPalettes")]
public sealed class AddUi13RequestedPalettes : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        ALTER TABLE dbo.Ui13Appearance DROP CONSTRAINT CK_Ui13Appearance_Palette;
        ALTER TABLE dbo.Ui13Appearance WITH CHECK ADD CONSTRAINT CK_Ui13Appearance_Palette
            CHECK (Palette IN ('ocean','cyan','emerald','plum','amber','slate','orange','espresso','blackgold'));
        """);

    protected override void Down(MigrationBuilder m) => m.Sql("""
        IF EXISTS (SELECT 1 FROM dbo.Ui13Appearance WHERE Palette IN ('orange','espresso','blackgold'))
            THROW 51016, 'Reset the newer appearance palettes before downgrading.', 1;
        ALTER TABLE dbo.Ui13Appearance DROP CONSTRAINT CK_Ui13Appearance_Palette;
        ALTER TABLE dbo.Ui13Appearance WITH CHECK ADD CONSTRAINT CK_Ui13Appearance_Palette
            CHECK (Palette IN ('ocean','cyan','emerald','plum','amber','slate'));
        """);
}
