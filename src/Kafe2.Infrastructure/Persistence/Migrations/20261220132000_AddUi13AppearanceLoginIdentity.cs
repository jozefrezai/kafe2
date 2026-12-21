using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Persistence.Migrations;

[DbContext(typeof(KafeDbContext))]
[Migration("20261220132000_AddUi13AppearanceLoginIdentity")]
public sealed class AddUi13AppearanceLoginIdentity : Migration
{
    protected override void Up(MigrationBuilder m)
    {
        m.Sql("""
            ALTER TABLE dbo.Ui13Appearance ADD
                [StoryPreset] varchar(12) COLLATE Latin1_General_100_BIN2 NOT NULL
                    CONSTRAINT DF_Ui13Appearance_StoryPreset DEFAULT 'standard' WITH VALUES,
                [MarkPreset] varchar(12) COLLATE Latin1_General_100_BIN2 NOT NULL
                    CONSTRAINT DF_Ui13Appearance_MarkPreset DEFAULT 'standard' WITH VALUES;
            """);
        m.Sql("""
            ALTER TABLE dbo.Ui13Appearance WITH CHECK ADD
                CONSTRAINT CK_Ui13Appearance_StoryPreset CHECK ([StoryPreset] IN ('standard','welcome','bushehr')),
                CONSTRAINT CK_Ui13Appearance_MarkPreset CHECK ([MarkPreset] IN ('standard','monogram'));
            """);
    }

    protected override void Down(MigrationBuilder m) => m.Sql("""
        IF EXISTS (SELECT 1 FROM dbo.Ui13Appearance WHERE [StoryPreset] <> 'standard' OR [MarkPreset] <> 'standard')
            THROW 51020, 'Reset saved login identity before downgrading.', 1;
        ALTER TABLE dbo.Ui13Appearance DROP CONSTRAINT CK_Ui13Appearance_StoryPreset, CK_Ui13Appearance_MarkPreset,
            DF_Ui13Appearance_StoryPreset, DF_Ui13Appearance_MarkPreset;
        ALTER TABLE dbo.Ui13Appearance DROP COLUMN [StoryPreset], [MarkPreset];
        """);
}
