using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kafe2.Infrastructure.Growth.Migrations
{
    /// <inheritdoc />
    public partial class GrowthReportingViews : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE VIEW v2.DailyBranchActivity AS
                SELECT BranchId, CONVERT(date,SWITCHOFFSET(StartsUtc,'+00:00')) AS UtcDay,
                       COUNT_BIG(*) AS BookingCount,
                       SUM(CONVERT(bigint,CASE WHEN State=2 THEN 1 ELSE 0 END)) AS ConfirmedCount,
                       SUM(CONVERT(bigint,CASE WHEN State=3 THEN 1 ELSE 0 END)) AS ArrivedCount
                FROM dbo.Bookings GROUP BY BranchId,CONVERT(date,SWITCHOFFSET(StartsUtc,'+00:00'));
                """);
            migrationBuilder.Sql("""
                CREATE VIEW v2.DailyDeliveryCosts AS
                SELECT Channel,CONVERT(date,SWITCHOFFSET(SentUtc,'+00:00')) AS UtcDay,
                       COUNT_BIG(*) AS SentCount,SUM(CONVERT(decimal(38,0),CostRial)) AS CostRial
                FROM v2.GrowthDeliveries WHERE State=2 AND SentUtc IS NOT NULL
                GROUP BY Channel,CONVERT(date,SWITCHOFFSET(SentUtc,'+00:00'));
                """);
        

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP VIEW v2.DailyDeliveryCosts;");
            migrationBuilder.Sql("DROP VIEW v2.DailyBranchActivity;");
        

        }
    }
}
