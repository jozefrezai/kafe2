using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Growth.Migrations;

[DbContext(typeof(KafeGrowthDbContext))]
[Migration("20261215062500_PreviewReportScheduleCities")]
public sealed class PreviewReportScheduleCities : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        CREATE TABLE v2.PreviewReportScheduleCities(
            ScheduleId uniqueidentifier NOT NULL,
            CityId uniqueidentifier NOT NULL,
            CONSTRAINT PK_V2_PreviewReportScheduleCities PRIMARY KEY(ScheduleId),
            CONSTRAINT FK_V2_PreviewReportScheduleCities_Schedule FOREIGN KEY(ScheduleId) REFERENCES v2.GrowthScheduledReports(Id),
            CONSTRAINT FK_V2_PreviewReportScheduleCities_City FOREIGN KEY(CityId) REFERENCES dbo.Cities(Id)
        );
        CREATE INDEX IX_V2_PreviewReportScheduleCities_City ON v2.PreviewReportScheduleCities(CityId);
        """);
    protected override void Down(MigrationBuilder m) => m.Sql("DROP TABLE v2.PreviewReportScheduleCities;");
}
