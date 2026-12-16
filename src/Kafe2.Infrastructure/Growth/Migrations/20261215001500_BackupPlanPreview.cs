using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Growth.Migrations;

[DbContext(typeof(KafeGrowthDbContext))]
[Migration("20261215001500_BackupPlanPreview")]
public sealed class BackupPlanPreview : Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        CREATE TABLE v2.BackupPlanPreview(
            Revision int NOT NULL CONSTRAINT PK_V2_BackupPlanPreview PRIMARY KEY,
            CadenceHours int NOT NULL,
            RetentionDays int NOT NULL,
            SavedBy uniqueidentifier NOT NULL,
            SavedUtc datetimeoffset NOT NULL,
            CONSTRAINT FK_V2_BackupPlanPreviewStaff FOREIGN KEY(SavedBy) REFERENCES dbo.AspNetUsers(Id),
            CONSTRAINT CK_V2_BackupPlanPreviewRange CHECK(Revision>0 AND CadenceHours IN (24,48,72,168) AND RetentionDays BETWEEN 7 AND 90)
        );
        """);
    protected override void Down(MigrationBuilder m)=>m.Sql("DROP TABLE v2.BackupPlanPreview;");
}
