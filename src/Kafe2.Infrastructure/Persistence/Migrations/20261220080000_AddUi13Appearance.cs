using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Persistence.Migrations;

[DbContext(typeof(KafeDbContext))]
[Migration("20261220080000_AddUi13Appearance")]
public sealed class AddUi13Appearance : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        CREATE TABLE dbo.Ui13Appearance (
            Surface varchar(12) COLLATE Latin1_General_100_BIN2 NOT NULL CONSTRAINT PK_Ui13Appearance PRIMARY KEY,
            Palette varchar(12) COLLATE Latin1_General_100_BIN2 NOT NULL,
            Revision int NOT NULL,
            CONSTRAINT CK_Ui13Appearance_Surface CHECK (Surface IN ('manager','marketer','owner','customer')),
            CONSTRAINT CK_Ui13Appearance_Palette CHECK (Palette IN ('ocean','cyan','emerald','plum','amber','slate')),
            CONSTRAINT CK_Ui13Appearance_Revision CHECK (Revision >= 0)
        );
        INSERT dbo.Ui13Appearance (Surface,Palette,Revision)
        VALUES ('manager','ocean',0),('marketer','ocean',0),('owner','ocean',0),('customer','ocean',0);
        """);

    protected override void Down(MigrationBuilder m) => m.Sql("""
        IF EXISTS (SELECT 1 FROM dbo.Ui13Appearance WHERE Palette <> 'ocean')
            THROW 51014, 'Reset saved appearance before downgrading.', 1;
        DROP TABLE dbo.Ui13Appearance;
        """);
}
