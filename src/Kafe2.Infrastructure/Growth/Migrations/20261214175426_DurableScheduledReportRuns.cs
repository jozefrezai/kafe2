using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kafe2.Infrastructure.Growth.Migrations
{
    /// <inheritdoc />
    public partial class DurableScheduledReportRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE TABLE v2.ScheduledReportRuns(
                 Id uniqueidentifier NOT NULL CONSTRAINT PK_V2_ScheduledReportRuns PRIMARY KEY,
                 ScheduleId uniqueidentifier NOT NULL,
                 ManagerId uniqueidentifier NOT NULL,
                 DueUtc datetimeoffset NOT NULL,
                 GeneratedUtc datetimeoffset NOT NULL,
                 Workbook varbinary(max) NOT NULL,
                 Sha256 char(64) NOT NULL,
                 BranchCount int NOT NULL,
                 NotificationQueued bit NOT NULL CONSTRAINT DF_V2_ScheduledReportRuns_Notified DEFAULT(0),
                 CONSTRAINT FK_V2_ReportRuns_Schedule FOREIGN KEY (ScheduleId) REFERENCES v2.GrowthScheduledReports(Id),
                 CONSTRAINT FK_V2_ReportRuns_Manager FOREIGN KEY (ManagerId) REFERENCES dbo.AspNetUsers(Id),
                 CONSTRAINT UQ_V2_ReportRuns_Due UNIQUE(ScheduleId,DueUtc),
                 CONSTRAINT CK_V2_ReportRuns_Bounds CHECK (BranchCount BETWEEN 1 AND 100 AND DATALENGTH(Workbook) BETWEEN 100 AND 10000000 AND GeneratedUtc>=DueUtc)
                );
                CREATE INDEX IX_V2_ReportRuns_Manager ON v2.ScheduledReportRuns(ManagerId,GeneratedUtc);
                """);
        

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TABLE v2.ScheduledReportRuns;");
        

        }
    }
}
